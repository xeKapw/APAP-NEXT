namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>
/// 祖赞卡之梯放置预测（ok-ap-main auto_jenga_task.JengaPlayer 的逐函数移植）。纯逻辑，不依赖 OpenCV 或 UI。
/// 所有时间单位为秒（与 Python perf_counter 一致），坐标是 1920×1080 归一化像素。
/// 对图八轨迹做带限重力二次谐波拟合，在预测地平线内求满足完整接触预算的最早落点。
/// </summary>
public sealed class JengaPlayer
{
    private readonly List<double[]> _history = [];
    private double? _releasedAt;
    private JengaPiece? _releasedPiece;
    private double? _missingSince;
    private double? _handoffTargetAt;
    private (double Low, double High)? _handoffWindow;
    private bool _handoffWaited;

    public JengaPlayer(double maxDelay = 0.16, bool greedyHighSway = false, bool greedyRelease = false)
    {
        MaxDelay = maxDelay;
        GreedyHighSway = greedyHighSway;
        GreedyRelease = greedyRelease;
    }

    public double MaxDelay { get; }
    public bool GreedyHighSway { get; }
    public bool GreedyRelease { get; }
    public double ReleaseDelay { get; private set; }
    public bool SawAbsence { get; private set; }
    public bool PlacementConfirmed { get; private set; }
    public double LastSeen { get; private set; } = double.NegativeInfinity;
    public JengaPrediction? Prediction { get; private set; }
    public (double Center, double Amplitude)? HorizontalGeometry { get; private set; }
    public double? HandoffDirection { get; private set; }
    public JengaRouteDebug? RouteDebug { get; private set; }

    public static double GoodMargin(string carriedKind, string towerKind, double scale) =>
        JengaPlayerSupport.GoodMargin(carriedKind, towerKind, scale);

    public static double FallDuration(double gap, double pixelsPerUnit) =>
        JengaPlayerSupport.FallDuration(gap, pixelsPerUnit);
    public void MarkReleased(double now, JengaPiece piece)
    {
        _handoffTargetAt = null;
        _handoffWindow = null;
        _handoffWaited = false;
        _releasedAt = now;
        _releasedPiece = piece;
        _missingSince = null;
        SawAbsence = false;
        PlacementConfirmed = false;
        _history.Clear();
    }

    public void ConfirmPlacement()
    {
        // 判定轮询消耗了旧图腾消失的那些帧。两个独立的成功帧证明接触并允许新鸟的图腾重新武装，
        // 即使它出生在上一个释放位置附近。
        PlacementConfirmed = true;
    }

    public void ResetMotion()
    {
        _history.Clear();
        Prediction = null;
        HorizontalGeometry = null;
        HandoffDirection = null;
        _handoffTargetAt = null;
        _handoffWindow = null;
        _handoffWaited = false;
    }

    /// <summary>
    /// update：返回是否得到可输入的释放窗口。observation 为 null/无鸟时更新时间缺失；所有时间为秒。
    /// </summary>
    public bool Update(JengaObservation? observation, double observedAt, double now, double inputLead = 0.045)
    {
        ReleaseDelay = 0.0;
        Prediction = null;
        if (_handoffTargetAt is { } handoffTarget && now > handoffTarget + MaxDelay)
        {
            _handoffTargetAt = null;
            _handoffWindow = null;
        }
        double age = now - observedAt;
        double leadCenter = inputLead;
        if (observedAt <= LastSeen || !(age >= 0 && age <= 0.18)) return false;
        LastSeen = observedAt;
        if (observation == null || observation.Bird == null)
        {
            if (_missingSince == null) _missingSince = observedAt;
            if (observedAt - _missingSince.Value >= 0.12) SawAbsence = true;
            return false;
        }
        JengaPiece carried = observation.Carried, tower = observation.Tower, bird = observation.Bird;
        _missingSince = null;
        if (_releasedAt is { } releasedAt)
        {
            if (now - releasedAt < 0.8) return false;
            if (!(SawAbsence || PlacementConfirmed) && _releasedPiece != null &&
                Math.Abs(carried.X - _releasedPiece.X) < Math.Max(120, carried.Width)) return false;
            // BeginMovement 重置新鸟相位。在确认接触后观察其第一段半程，而不是假定屏幕方向或预制体旋转。
            if (PlacementConfirmed && HorizontalGeometry is { } geometry && now - releasedAt <= 1.6)
            {
                double releaseDisplacement = bird.X - geometry.Center;
                if (Math.Abs(releaseDisplacement) > 0.2 * geometry.Amplitude)
                    HandoffDirection = Math.CopySign(1.0, releaseDisplacement);
            }
            _releasedAt = null;
            _history.Clear();
        }
        if (_history.Count > 0)
        {
            double[] previous = _history[^1];
            bool cameraJump = Math.Abs(tower.Top - previous[4]) > 35 &&
                              Math.Abs(tower.Bottom - previous[7]) > 35;
            if (observedAt - previous[0] > 2 * Math.PI / 1.6)
            {
                // 部分轨道遮挡可以保留已验证的原生时钟。超过一圈后在同一交叉校验和投影/误差余量下重新拟合短弧数据。
                // 无论哪种情况都保留已测得的横向轨道。冻结帧或离开场景仍会清除所有先前数据。
                _history.Clear();
            }
            // 相机随新层垂直移动：只保留横向轨道，重新拟合高度与塔运动。
            else if (cameraJump) _history.Clear();
        }
        _history.Add([observedAt, carried.X, carried.Bottom, tower.X, tower.Top, bird.X, bird.Bottom, tower.Bottom]);
        _history.RemoveAll(row => observedAt - row[0] >= 6.0);
        // 半个周期即可识别原生谐波，不必为每个新图腾等待完整一圈；保留样本和残差门限。
        double span = _history[^1][0] - _history[0][0];
        bool shortObservation = span < 2.0;
        if (_history.Count < (shortObservation ? 6 : 12) || span < 0.6 ||
            (shortObservation && HorizontalGeometry == null)) return false;
        int n = _history.Count;
        var points = new double[n, 8];
        for (int i = 0; i < n; i++)
            for (int c = 0; c < 8; c++) points[i, c] = _history[i][c];
        var birdColumns = new double[n];
        for (int i = 0; i < n; i++) birdColumns[i] = points[i, 5];
        if (JengaMath.Range(birdColumns) < 100) return false;
        var xOffsets = new double[n];
        for (int i = 0; i < n; i++) xOffsets[i] = points[i, 1] - points[i, 5];
        double xOffset = JengaMath.Median(xOffsets);
        // 头部与光照会移动颈部垂直颜色边。先用鸟的水平轨道恢复相位，再测完整雕塑的垂直锚点，
        // 不把边缘抖动反馈回相位与继承的横向速度。
        var fitPoints = new double[n, 3];
        for (int i = 0; i < n; i++) { fitPoints[i, 0] = points[i, 0]; fitPoints[i, 1] = points[i, 5]; fitPoints[i, 2] = points[i, 2]; }
        var (phases, fitGeometry, _) = JengaMath.FitFigureEightPhase(
            fitPoints, shortObservation ? HorizontalGeometry : null, useVertical: false);
        double center = fitGeometry.Cx, amplitude = fitGeometry.Amplitude;
        double verticalCenter = fitGeometry.Cy, verticalAmplitude = fitGeometry.Vertical;
        double phase = phases[^1];
        var offsets = new double[n];
        for (int i = 0; i < n; i++) offsets[i] = points[i, 2] + verticalAmplitude * Math.Sin(2 * phases[i]);
        double yOffset = JengaMath.Median(offsets);
        var consistency = new bool[n];
        for (int i = 0; i < n; i++) consistency[i] = Math.Abs(offsets[i] - yOffset) <= 25;
        int consistentCount = 0;
        foreach (bool ok in consistency) if (ok) consistentCount++;
        // 缓存躯干或火花能移动检测边而不移动悬挂身体。只从清晰多数拟合附着，且从不依据同一簇外的帧释放。
        if (!consistency[^1] || consistentCount < 6 || consistentCount / (double)n < 0.6) return false;
        var consistentOffsets = new List<double>(consistentCount);
        for (int i = 0; i < n; i++) if (consistency[i]) consistentOffsets.Add(offsets[i]);
        verticalCenter = JengaMath.Median(consistentOffsets);
        var filteredPhases = new double[consistentCount];
        var filtered = new double[consistentCount, 8];
        int row = 0;
        for (int i = 0; i < n; i++)
        {
            if (!consistency[i]) continue;
            filteredPhases[row] = phases[i];
            for (int c = 0; c < 8; c++) filtered[row, c] = points[i, c];
            row++;
        }
        phases = filteredPhases;
        points = filtered;
        n = consistentCount;
        var errorXValues = new double[n];
        var errorYValues = new double[n];
        var phaseTimes = new double[n];
        for (int i = 0; i < n; i++)
        {
            errorXValues[i] = Math.Abs(center + amplitude * Math.Sin(phases[i]) - points[i, 5]);
            errorYValues[i] = Math.Abs(verticalCenter - verticalAmplitude * Math.Sin(2 * phases[i]) - points[i, 2]);
            phaseTimes[i] = (phases[i] - phase) / 1.6;
        }
        double errorX = JengaMath.Quantile(errorXValues, 0.9);
        double errorY = JengaMath.Quantile(errorYValues, 0.9);
        var geometricBirdX = new double[] { center, amplitude * Math.Cos(phase), amplitude * Math.Sin(phase) };
        var birdX = (double[])geometricBirdX.Clone();
        birdX[0] += xOffset;
        var birdY = new double[]
        {
            verticalCenter, -verticalAmplitude * Math.Cos(2 * phase), -verticalAmplitude * Math.Sin(2 * phase),
        };
        var phasePoints = new double[n, 8];
        for (int i = 0; i < n; i++)
        {
            for (int c = 0; c < 8; c++) phasePoints[i, c] = points[i, c];
            phasePoints[i, 0] = phaseTimes[i];
        }
        var offsetErrors = new double[n];
        for (int i = 0; i < n; i++) offsetErrors[i] = Math.Abs(points[i, 1] - points[i, 5] - xOffset);
        double offsetError = JengaMath.Quantile(offsetErrors, 0.7);
        double[]? attachment = null;
        if (!shortObservation)
        {
            // 渲染雕塑绕轨道时相对颈部移动；常量附着把运动两侧混进误差预算，还会偏置预测释放。
            var attachmentPoints = new double[n, 2];
            for (int i = 0; i < n; i++)
            {
                attachmentPoints[i, 0] = phaseTimes[i];
                attachmentPoints[i, 1] = points[i, 1] - points[i, 5];
            }
            var (attachmentCoeff, attachmentError) = JengaPlayerSupport.Harmonic(attachmentPoints, 1, 1.6);
            if (JengaMath.Hypot(attachmentCoeff[1], attachmentCoeff[2]) <= 0.15 * amplitude / 1.25 &&
                attachmentError < offsetError)
            {
                attachment = attachmentCoeff;
                birdX = new double[]
                {
                    geometricBirdX[0] + attachment[0], geometricBirdX[1] + attachment[1],
                    geometricBirdX[2] + attachment[2],
                };
                offsetError = attachmentError;
            }
        }
        // 新轮廓可能在释放帧突然偏移，而历史分位数仍看似精确。也要为当前分歧留预算；绝不用最新身体否定的附着拟合释放。
        offsetError = Math.Max(offsetError, 2 * Math.Abs(carried.X - JengaPlayerSupport.Value(birdX, 1.6, 0.0)));
        // 塔动画在 Update 推进，鸟在 FixedUpdate；仅当两者各自解释自身历史时才比较预测。
        var (towerGeometric, geometricError) = JengaPlayerSupport.Harmonic(phasePoints, 3, Math.PI / 2);
        var (towerX, errorTower) = JengaPlayerSupport.Harmonic(points, 3, Math.PI / 2);
        double scale = amplitude / 1.25;
        if (!(150 < scale && scale < 300) || Math.Max(errorX, errorTower) > 5) return false;
        // 移动的锚点可解释小的姿态变化。分歧大于四分之一图腾高度意味着悬挂几何本身不可靠，即使在低横速交叉点。
        if (errorY > (carried.Bottom - carried.Top) / 4) return false;
        if (!shortObservation) HorizontalGeometry = (fitGeometry.Cx, fitGeometry.Amplitude);
        // 承接面的时钟另行测量。短拟合保留其投影误差，并要求已测轨道。
        // 已知原生脚到面的距离也能在猫头鹰冠部缺失时恢复承接面。从完整原生几何恢复第一次扫掠接触。
        double? receiverHeight = tower.Kind switch { "monkey" => 0.755, "owl" => 0.679, _ => null };
        double heldHeight = (carried.Bottom - carried.Top) / scale;
        bool completeHeld = (carried.Kind != "rabbit" && 0.73 <= heldHeight && heldHeight <= 0.78) ||
                            (carried.Kind == "rabbit" && 0.84 <= heldHeight && heldHeight <= 0.98);
        bool measuredContact = (!shortObservation || (GreedyRelease && span >= 0.8)) &&
                               (GreedyRelease || (GreedyHighSway && JengaMath.Hypot(towerX[1], towerX[2]) >= 0.6 * scale)) &&
                               receiverHeight != null &&
                               (tower.Kind == "owl" ? 0.62 : 0.70) <= (tower.Bottom - tower.Top) / scale &&
                               (tower.Bottom - tower.Top) / scale <= 0.86 && completeHeld &&
                               Math.Min(carried.Confidence, tower.Confidence) >= 0.75 &&
                               errorY <= 0.04 * scale && offsetError <= 0.03 * scale;
        double contactClockStep = measuredContact ? 0.0 : 1.0 / 60;
        double contactCenterStep = measuredContact ? 0.0 : 1.0 / 60;
        double contactTop = measuredContact ? tower.Bottom - receiverHeight!.Value * scale : tower.Top;
        double footOffset = measuredContact
            ? (carried.Kind is "monkey" or "rabbit" ? 0.005 : 0.009) * scale : 0.0;

        (double Error, double Duration) Landing(double delay, double flightError = 0.0,
            double contactTickError = 0.0)
        {
            double releaseTime = age + leadCenter + delay;
            double bottom = JengaPlayerSupport.Value(birdY, 3.2, releaseTime);
            // 原生控制器以移动子步扫到第一次接触。已知承接面用该接触作为名义时间；不确定裁剪保留完整固定步中心。
            double duration = Math.Max(0.0,
                JengaPlayerSupport.FallDuration(contactTop - bottom + footOffset, scale) + contactCenterStep + flightError);
            double x = JengaPlayerSupport.Value(birdX, 1.6, releaseTime) + JengaPlayerSupport.Velocity(birdX, 1.6, releaseTime) * duration;
            // 不确定飞行对两件身体同时变长/短：雕塑保持横向速度，承接面继续摇摆。承接面物理步独立。
            double target = JengaPlayerSupport.Value(towerX, Math.PI / 2,
                releaseTime + duration + contactClockStep + contactTickError);
            return (x - target, duration);
        }

        double left = 0.0, right = MaxDelay;
        if (right <= 0) return false;
        if (Landing(left).Error * Landing(right).Error < 0)
        {
            for (int i = 0; i < 15; i++)
            {
                double middle = (left + right) / 2;
                if (Landing(left).Error * Landing(middle).Error <= 0) right = middle;
                else left = middle;
            }
            ReleaseDelay = (left + right) / 2;
        }
        else
        {
            // Good 允许非零中心偏差。大塔可与鸟一起移动很多周期而不交叉中心；仍用完整接触误差预算检验最近落点，绝不要求先有根。
            double[] delays = JengaMath.Linspace(left, right, 17);
            double best = delays[0], bestAbs = Math.Abs(Landing(best).Error);
            foreach (double delay in delays.Skip(1))
            {
                double value = Math.Abs(Landing(delay).Error);
                if (value < bestAbs) { bestAbs = value; best = delay; }
            }
            ReleaseDelay = best;
        }
        var phaseJitterSamples = new double[n - 1];
        for (int i = 1; i < n; i++)
            phaseJitterSamples[i - 1] = Math.Abs((phases[i] - phases[i - 1]) - 1.6 * (points[i, 0] - points[i - 1, 0]));
        double phaseJitter = JengaMath.Quantile(phaseJitterSamples, 0.9) / 1.6;
        // 保留已配置的渲染运动补偿。有效自由飞行时钟包含刚体插值，不只是 Windows 按键处理间期。
        double timingUncertainty = Math.Max(1.0 / 60, Math.Max(inputLead - 1.0 / 30, phaseJitter / 2));
        // 原生接触从第一次扫掠开始，可能在该移动子步末尾完成。它不能比第一次接触早半个完整物理步。
        double impactSpeed = Math.Min(10.0, 49.05 * Landing(ReleaseDelay).Duration);
        double anchorReserve = (measuredContact ? 0.01 : 0.08) / Math.Max(1.0, impactSpeed);
        double contactReserve = measuredContact ? Math.Max(1.0 / 60, 0.15 / Math.Max(1.0, impactSpeed)) : 1.0 / 60;
        double flightUncertainty = Math.Max(contactReserve + anchorReserve, phaseJitter / 2);
        var releaseJitter = new double[] { -timingUncertainty, 0.0, timingUncertainty };
        double flightEarly = measuredContact
            ? anchorReserve + Math.Max(0.0, phaseJitter / 2 - contactReserve)
            : flightUncertainty;
        var flightJitter = new double[] { -flightEarly, 0.0, flightUncertainty };
        var contactJitter = new double[] { -contactClockStep, 0.0, contactClockStep };

        double ContactBound(double delay)
        {
            var releases = new double[3];
            var angles = new double[3];
            var bottoms = new double[3];
            var falls = new double[3];
            for (int i = 0; i < 3; i++)
            {
                releases[i] = age + leadCenter + delay + releaseJitter[i];
                angles[i] = 1.6 * releases[i];
                bottoms[i] = birdY[0] + birdY[1] * Math.Sin(2 * angles[i]) +
                            birdY[2] * Math.Cos(2 * angles[i]);
                falls[i] = JengaPlayerSupport.FallDuration(contactTop - bottoms[i] + footOffset, scale) + contactCenterStep;
            }
            double worst = 0;
            for (int i = 0; i < 3; i++)
            {
                double position = birdX[0] + birdX[1] * Math.Sin(angles[i]) + birdX[2] * Math.Cos(angles[i]);
                double velocity = 1.6 * (birdX[1] * Math.Cos(angles[i]) - birdX[2] * Math.Sin(angles[i]));
                for (int j = 0; j < 3; j++)
                {
                    double duration = Math.Max(0.0, falls[i] + flightJitter[j]);
                    double fallingX = position + velocity * duration;
                    for (int k = 0; k < 3; k++)
                    {
                        // 每个飞行时长由雕塑漂移与承接面时钟共享；未测承接面保留独立 tick。
                        double contact = releases[i] + duration + contactClockStep + contactJitter[k];
                        double receiver = towerX[0] + towerX[1] * Math.Sin(Math.PI / 2 * contact) +
                                          towerX[2] * Math.Cos(Math.PI / 2 * contact);
                        worst = Math.Max(worst, Math.Abs(fallingX - receiver));
                    }
                }
            }
            return worst;
        }

        // 最近的名义中心不一定最安全。折返点附近，较近的 Good 可能比稍远的 Good 有更小的完整时序包络；不扩大边界而比较该包络。
        var candidates = new List<double> { ReleaseDelay };
        candidates.AddRange(JengaMath.Linspace(0.0, MaxDelay, 17));
        double bestCandidate = candidates[0], bestBound = ContactBound(bestCandidate);
        foreach (double candidate in candidates.Skip(1))
        {
            double bound = ContactBound(candidate);
            if (bound < bestBound) { bestBound = bound; bestCandidate = candidate; }
        }
        ReleaseDelay = bestCandidate;
        left = Math.Max(0.0, ReleaseDelay - MaxDelay / 16);
        right = Math.Min(MaxDelay, ReleaseDelay + MaxDelay / 16);
        for (int i = 0; i < 8; i++)
        {
            double a = (2 * left + right) / 3, b = (left + 2 * right) / 3;
            if (ContactBound(a) < ContactBound(b)) right = b; else left = a;
        }
        double refined = (left + right) / 2;
        if (ContactBound(refined) < ContactBound(ReleaseDelay)) ReleaseDelay = refined;
        // 短弧需要额外余量，并在剩余短观测区间内淡出：1.2 秒处的一帧新数据不能突然在快速交叉时移除 22 px 的保护。
        double shortReserve = shortObservation
            ? 22.0 * Math.Min(1.0, Math.Max(0.0, (2.0 - span) / 0.8)) : 0.0;
        if (measuredContact)
        {
            // 完整原生锚点移除通用未知身体余量；拟合短弧仍保留外推协方差、观测残差与完整释放/飞行包络。
            shortReserve = 0.0;
        }
        double[,]? inverseDesign = null;
        if (shortObservation)
        {
            var design = new double[n, 3];
            for (int i = 0; i < n; i++)
            {
                design[i, 0] = 1;
                design[i, 1] = Math.Sin(Math.PI / 2 * (points[i, 0] - observedAt));
                design[i, 2] = Math.Cos(Math.PI / 2 * (points[i, 0] - observedAt));
            }
            inverseDesign = JengaMath.PseudoInverse(design);
        }
        var timedPoints = new List<double[]>();
        for (int i = 0; i < n; i++)
            if (points[i, 0] > observedAt - 3.5)
                timedPoints.Add([points[i, 0], points[i, 1], points[i, 2], points[i, 3], points[i, 4],
                    points[i, 5], points[i, 6], points[i, 7]]);
        var timedArray = new double[timedPoints.Count, 8];
        for (int i = 0; i < timedPoints.Count; i++)
            for (int c = 0; c < 8; c++) timedArray[i, c] = timedPoints[i][c];
        var (timedBird, _) = JengaPlayerSupport.Harmonic(timedArray, 5, 1.6);

        double CandidateError(double delay, bool forecast = false)
        {
            double release = age + leadCenter + delay;
            double duration = Landing(delay).Duration;
            double contact = release + duration + contactClockStep;
            double towerClockError = geometricError <= 5
                ? Math.Abs(JengaPlayerSupport.Value(towerX, Math.PI / 2, contact) - JengaPlayerSupport.Value(towerGeometric, Math.PI / 2, contact))
                : 0.0;
            double birdClockError = Math.Abs(JengaPlayerSupport.Value(geometricBirdX, 1.6, release) - JengaPlayerSupport.Value(timedBird, 1.6, release));
            if (!forecast && towerClockError > 8) return double.PositiveInfinity;
            if (!forecast && birdClockError > 6) return double.PositiveInfinity;
            // 远处交接只请求稍后的观测。把其时钟分歧计为额外不确定度；实际输入仍在新观测几何下保持两项原始硬交叉校验。
            double clockReserve = forecast
                ? Math.Max(0.0, towerClockError - 8) + Math.Max(0.0, birdClockError - 6) : 0.0;
            double fitBudget = 2 * (errorX + errorTower);
            if (inverseDesign != null)
            {
                var projection = new double[] { 1, Math.Sin(Math.PI / 2 * contact), Math.Cos(Math.PI / 2 * contact) };
                double sum = 0;
                for (int k = 0; k < n; k++)
                {
                    double value = 0;
                    for (int l = 0; l < 3; l++) value += projection[l] * inverseDesign[l, k];
                    sum += Math.Abs(value);
                }
                double towerProjectionError = Math.Max(1.0, errorTower) * sum;
                fitBudget = 2 * errorX + Math.Max(2 * errorTower, towerProjectionError);
            }
            double impactSpeed = Math.Min(10 * scale, 49.05 * scale * duration);
            double relative = JengaPlayerSupport.Velocity(birdX, 1.6, release) - JengaPlayerSupport.Velocity(towerX, Math.PI / 2, contact);
            return ContactBound(delay) + Math.Max(shortReserve, fitBudget) + offsetError +
                   errorY * Math.Abs(relative) / Math.Max(1, impactSpeed) + clockReserve;
        }

        // 允许的小偏差会积累成远离鸟轨道的塔。用反馈把目标导向实测中心，但只在满足完整不变 Good 守卫的候选里选。
        double centerDisplacement = center - towerX[0];
        double correction = Math.CopySign(Math.Max(0.0, Math.Abs(centerDisplacement) - 0.025 * scale), centerDisplacement);
        double desiredOffset = Math.Clamp(0.65 * correction, -0.055 * scale, 0.055 * scale);
        left = 0.0;
        right = MaxDelay;
        if ((Landing(left).Error - desiredOffset) * (Landing(right).Error - desiredOffset) < 0)
        {
            for (int i = 0; i < 15; i++)
            {
                double middle = (left + right) / 2;
                if ((Landing(left).Error - desiredOffset) * (Landing(middle).Error - desiredOffset) <= 0)
                    right = middle;
                else left = middle;
            }
            candidates.Add((left + right) / 2);
        }
        candidates.Add(ReleaseDelay);
        double landingMargin = JengaPlayerSupport.GoodMargin(carried.Kind, tower.Kind, scale);
        bool greedy = GreedyRelease || (GreedyHighSway && JengaMath.Hypot(towerX[1], towerX[2]) >= 0.6 * scale);
        if (greedy)
        {
            _handoffTargetAt = null;
            _handoffWindow = null;
        }
        if (_handoffTargetAt is { } scheduledTarget)
        {
            double remaining = Math.Max(0.0, scheduledTarget - now);
            // 已安排的交接是一个预测，不是丢弃之后安全输入窗口的许可。新几何不再支持完整接触预算时立即取消它。
            if (CandidateError(remaining, remaining > MaxDelay) > landingMargin)
            {
                if (_handoffWindow == null) _handoffWindow = (scheduledTarget - 0.125, scheduledTarget + 0.125);
                double windowLower = Math.Max(0.0, _handoffWindow.Value.Low - now);
                double windowUpper = Math.Max(0.0, _handoffWindow.Value.High - now);
                double HandoffError(double delay) => CandidateError(delay, delay > MaxDelay);
                double[] handoffDelays = JengaMath.Linspace(windowLower, windowUpper, 17);
                double handoffBest = handoffDelays[0], handoffBestError = HandoffError(handoffBest);
                foreach (double delay in handoffDelays.Skip(1))
                {
                    double error = HandoffError(delay);
                    if (error < handoffBestError) { handoffBestError = error; handoffBest = delay; }
                }
                double hLeft = Math.Max(windowLower, handoffBest - (windowUpper - windowLower) / 16);
                double hRight = Math.Min(windowUpper, handoffBest + (windowUpper - windowLower) / 16);
                for (int i = 0; i < 8; i++)
                {
                    double a = (2 * hLeft + hRight) / 3, b = (hLeft + 2 * hRight) / 3;
                    if (HandoffError(a) < HandoffError(b)) hRight = b; else hLeft = a;
                }
                double handoffRefined = (hLeft + hRight) / 2;
                if (HandoffError(handoffRefined) < HandoffError(handoffBest)) handoffBest = handoffRefined;
                if (HandoffError(handoffBest) <= landingMargin) _handoffTargetAt = now + handoffBest;
                else { _handoffTargetAt = null; _handoffWindow = null; }
            }
        }
        var safe = new List<(double Delay, double Error)>();
        foreach (double delay in candidates)
        {
            double candidateError = CandidateError(delay);
            if (candidateError <= landingMargin) safe.Add((delay, candidateError));
        }
        if (safe.Count == 0) return false;

        // 第一个安全的快速交叉可能在修正根进入输入地平线前向外。只等待同一附近的交叉，加有界 200 ms 与完整预测。
        if (!greedy && !shortObservation && _handoffTargetAt == null)
        {
            (double Delay, double Error) current = safe[0];
            double currentAbs = Math.Abs(Landing(current.Delay).Error - desiredOffset);
            foreach (var item in safe.Skip(1))
            {
                double value = Math.Abs(Landing(item.Delay).Error - desiredOffset);
                if (value < currentAbs) { currentAbs = value; current = item; }
            }
            left = MaxDelay;
            right = MaxDelay + 0.2;
            if ((Landing(left).Error - desiredOffset) * (Landing(right).Error - desiredOffset) < 0)
            {
                for (int i = 0; i < 15; i++)
                {
                    double middle = (left + right) / 2;
                    if ((Landing(left).Error - desiredOffset) * (Landing(middle).Error - desiredOffset) <= 0)
                        right = middle;
                    else left = middle;
                }
                double delay = (left + right) / 2;
                if (Math.Abs(Landing(delay).Error - desiredOffset) + 5 < currentAbs &&
                    CandidateError(delay, forecast: true) <= landingMargin) return false;
            }
        }
        RouteDebug = null;
        if (!greedy && HandoffDirection is { } handoffDirection &&
            JengaMath.Hypot(towerX[1], towerX[2]) >= 0.3 * scale)
        {
            // 快速的下次交叉可能留在 Good 内不足 50 ms。在比较两个交接前先解决这个机会。
            double[] taus = JengaMath.Arange(1.4, 5.41, 0.0125);
            int tauCount = taus.Length;
            var releaseOffsets = new double[tauCount, 3];
            var futureX = new double[tauCount, 3];
            var futureV = new double[tauCount, 3];
            var futureBottom = new double[tauCount, 3];
            for (int t = 0; t < tauCount; t++)
            {
                for (int j = 0; j < 3; j++)
                {
                    double releaseOffset = taus[t] + releaseJitter[j];
                    releaseOffsets[t, j] = releaseOffset;
                    futureX[t, j] = center + xOffset + handoffDirection * amplitude * Math.Sin(1.6 * releaseOffset);
                    futureV[t, j] = handoffDirection * amplitude * 1.6 * Math.Cos(1.6 * releaseOffset);
                    futureBottom[t, j] = verticalCenter - verticalAmplitude * Math.Sin(3.2 * releaseOffset);
                }
            }
            var towerTops = new double[n];
            for (int i = 0; i < n; i++) towerTops[i] = points[i, 4];
            double meanTop = JengaMath.Median(towerTops);
            double[] gapOffsets = [-0.16, 0.0, 0.06];
            var fall = new double[3, tauCount, 3];
            var flights = new double[3, tauCount, 3, 3];
            var futureLanding = new double[3, tauCount, 3, 3];
            for (int a = 0; a < 3; a++)
            {
                for (int t = 0; t < tauCount; t++)
                {
                    for (int j = 0; j < 3; j++)
                    {
                        double gap = meanTop - futureBottom[t, j] + scale * gapOffsets[a];
                        double fallTime = JengaPlayerSupport.FallDuration(gap, scale) + 1.0 / 60;
                        fall[a, t, j] = fallTime;
                        for (int k = 0; k < 3; k++)
                        {
                            double flight = fallTime + (k == 0 ? -flightUncertainty : k == 2 ? flightUncertainty : 0.0);
                            flights[a, t, j, k] = flight;
                            futureLanding[a, t, j, k] = futureX[t, j] + futureV[t, j] * flight;
                        }
                    }
                }
            }
            double towerAmplitude = JengaMath.Hypot(towerX[1], towerX[2]);
            double gain = (towerAmplitude + 0.10 * scale) / towerAmplitude;
            double nextMargin = JengaPlayerSupport.GoodMargin("", carried.Kind, scale);
            var nextReserve = new double[tauCount];
            for (int t = 0; t < tauCount; t++)
            {
                double observationSpan = Math.Max(0.0, taus[t] - 0.75);
                nextReserve[t] = 22.0 * Math.Clamp((2.0 - observationSpan) / 0.8, 0.0, 1.0);
            }
            double nextFit = Math.Max(4.0, 2 * (errorX + errorTower));
            double spawnUncertainty = timingUncertainty + flightUncertainty + 1.0 / 60;
            // 下一段行程会重新观测，因此每个可能重置可各自选择释放窗口。变化的附着需要一整圈才信任自适应预测；
            // 在那之前保留更强的共同窗口估计与当前 Good。
            var tiedColumns = new double[n];
            for (int i = 0; i < n; i++) tiedColumns[i] = points[i, 1] - points[i, 5];
            bool adaptiveRoute = span >= 2 * Math.PI / 1.6 || JengaMath.Range(tiedColumns) <= 10 ||
                                 (!shortObservation && attachment != null &&
                                  JengaMath.Hypot(attachment[1], attachment[2]) <= 5);
            var spawnJitter = new double[] { -spawnUncertainty, 0.0, spawnUncertainty };
            var tickJitter = new double[] { -1.0 / 60, 0.0, 1.0 / 60 };

            (double Score, double Bound) RouteScore(double delay)
            {
                double nominal = Landing(delay).Error;
                double flightNow = Landing(delay).Duration;
                // 下一次 BeginMovement 接近实际接触开始。小的调度偏移只用于路径估计，绝不是守卫。
                double spawn = age + leadCenter + delay + flightNow + 1.0 / 60 + 1.0 / 30;
                int spawnCases = adaptiveRoute ? 3 : 1;
                double maxEarliest = double.NegativeInfinity;
                double maxMinBudget = double.NegativeInfinity;
                for (int a = 0; a < 3; a++)
                {
                    for (int si = 0; si < spawnCases; si++)
                    {
                        double minAll = double.PositiveInfinity;
                        double firstGood = -1;
                        for (int t = 0; t < tauCount; t++)
                        {
                            double minBudget = double.PositiveInfinity;
                            for (int j = 0; j < 3; j++)
                            {
                                for (int k = 0; k < 3; k++)
                                {
                                    double contactBase = spawn + releaseOffsets[t, j] + flights[a, t, j, k] + 1.0 / 60;
                                    double falling = futureLanding[a, t, j, k];
                                    for (int ci = 0; ci < 3; ci++)
                                    {
                                        double baseContact = contactBase + tickJitter[ci];
                                        int firstSpawn = adaptiveRoute ? si : 0;
                                        int lastSpawn = adaptiveRoute ? si : 2;
                                        for (int sj = firstSpawn; sj <= lastSpawn; sj++)
                                        {
                                            // 接触与下一次移动重置是分开的事件。把当前释放/下落包络带入重置；
                                            // 否则名义上容易的下一段行程实际可能很快。
                                            double contact = baseContact + spawnJitter[sj];
                                            double futureTarget = towerX[0] + nominal + gain *
                                                (towerX[1] * Math.Sin(Math.PI / 2 * contact) +
                                                 towerX[2] * Math.Cos(Math.PI / 2 * contact));
                                            double budget = Math.Abs(falling - futureTarget) + nextReserve[t] +
                                                            4.0 + offsetError;
                                            if (budget < minBudget) minBudget = budget;
                                        }
                                    }
                                }
                            }
                            if (minBudget < minAll) minAll = minBudget;
                            if (firstGood < 0 && minBudget <= nextMargin) firstGood = taus[t];
                        }
                        double earliest = firstGood >= 0 ? firstGood : 9.0 + minAll / 30;
                        if (earliest > maxEarliest) maxEarliest = earliest;
                        if (minAll > maxMinBudget) maxMinBudget = minAll;
                    }
                }
                return (delay + flightNow + maxEarliest, maxMinBudget);
            }

            var ranked = new List<(double Score, double Bound, double Delay, double Error)>();
            foreach (var (delay, error) in safe)
            {
                var (score, bound) = RouteScore(delay);
                ranked.Add((score, bound, delay, error));
            }
            double bestScore = double.PositiveInfinity;
            foreach (var item in ranked) if (item.Score < bestScore) bestScore = item.Score;
            (double Score, double Bound, double Delay, double Error)? currentChoice = null;
            double currentValue = double.PositiveInfinity, currentTieError = double.PositiveInfinity;
            foreach (var item in ranked)
            {
                if (item.Score > bestScore + 0.15) continue;
                double value = Math.Abs(Landing(item.Delay).Error - desiredOffset);
                if (currentChoice == null || value < currentValue ||
                    (value == currentValue && item.Error < currentTieError))
                {
                    currentChoice = item;
                    currentValue = value;
                    currentTieError = item.Error;
                }
            }
            var current = currentChoice!.Value;
            double currentScore = current.Score, currentBound = current.Bound;
            double currentDelay = current.Delay, currentError = current.Error;
            // 短的当前 Good 也必须支持下一次重置。若支持，可直接用该行程而不等完整弧；否则收集更长历史再做远交接计划。
            if (shortObservation && currentBound > nextMargin) return false;
            if (shortObservation)
            {
                safe = [(currentDelay, currentError)];
            }
            else if (_handoffTargetAt is { } targetAt)
            {
                if (now + MaxDelay < targetAt) return false;
                var nearest = safe[0];
                double nearestDistance = Math.Abs(now + nearest.Delay - targetAt);
                foreach (var item in safe.Skip(1))
                {
                    double distance = Math.Abs(now + item.Delay - targetAt);
                    if (distance < nearestDistance) { nearestDistance = distance; nearest = item; }
                }
                safe = [nearest];
                _handoffTargetAt = null;
                _handoffWindow = null;
            }
            else if (!_handoffWaited)
            {
                double horizon = 2 * Math.PI / 1.6;
                var futureDelays = new List<double>(JengaMath.Arange(MaxDelay, horizon, 0.125));
                var leftDelays = new List<double> { MaxDelay };
                leftDelays.AddRange(futureDelays);
                var rightDelays = new List<double>(futureDelays) { horizon };
                for (int i = 0; i < leftDelays.Count; i++)
                {
                    double leftDelay = leftDelays[i], rightDelay = rightDelays[i];
                    if (!(Landing(leftDelay).Error * Landing(rightDelay).Error < 0)) continue;
                    for (int step = 0; step < 15; step++)
                    {
                        double middle = (leftDelay + rightDelay) / 2;
                        if (Landing(leftDelay).Error * Landing(middle).Error <= 0) rightDelay = middle;
                        else leftDelay = middle;
                    }
                    futureDelays.Add((leftDelay + rightDelay) / 2);
                }
                var alternatives = new List<(double Score, double Delay, double Error, double Bound)>();
                foreach (double delay in futureDelays)
                {
                    double error = CandidateError(delay, forecast: true);
                    // 这个预测只安排一次新观测。其完整当前接触守卫在输入前必须再次通过；加第二个路径余量会拒绝唯一避免长反相等待的交接。
                    if (error > landingMargin) continue;
                    var (score, nextBound) = RouteScore(delay);
                    alternatives.Add((score, delay, error, nextBound));
                }
                if (alternatives.Count > 0)
                {
                    // 未知未来面可能让所有路径都略超保守的下一图腾边界。优先明显更好的下一接触，而不是把两条都当便宜任意等待并取反相交接。
                    (double Score, double Delay, double Error, double Bound) best = alternatives[0];
                    foreach (var alternative in alternatives.Skip(1))
                    {
                        bool better = currentBound > nextMargin
                            ? alternative.Bound < best.Bound ||
                              (alternative.Bound == best.Bound && alternative.Score < best.Score)
                            : alternative.Score < best.Score ||
                              (alternative.Score == best.Score && alternative.Delay < best.Delay) ||
                              (alternative.Score == best.Score && alternative.Delay == best.Delay &&
                               alternative.Error < best.Error) ||
                              (alternative.Score == best.Score && alternative.Delay == best.Delay &&
                               alternative.Error == best.Error && alternative.Bound < best.Bound);
                        if (better) best = alternative;
                    }
                    RouteDebug = new JengaRouteDebug(currentScore, currentDelay, currentError, currentBound,
                        best.Score, best.Delay, best.Error, best.Bound);
                    bool faster = best.Score + 0.75 < currentScore && best.Bound <= nextMargin;
                    bool betterContact = currentBound > nextMargin &&
                        (adaptiveRoute || best.Bound <= nextMargin) &&
                        best.Bound + Math.Max(3.0, 2 * (errorX + errorTower)) < currentBound;
                    if (faster || betterContact)
                    {
                        _handoffTargetAt = now + best.Delay;
                        // 在这个原接触邻域内重拟合；重复观测不得把等待不断向后滚。
                        _handoffWindow = (_handoffTargetAt.Value - 0.125, _handoffTargetAt.Value + 0.125);
                        _handoffWaited = true;
                        return false;
                    }
                    safe = [(currentDelay, currentError)];
                }
                else safe = [(currentDelay, currentError)];
            }
            else safe = [(currentDelay, currentError)];
        }
        (double Delay, double Error) selected = safe[0];
        double selectedValue = greedy ? selected.Delay : Math.Abs(Landing(selected.Delay).Error - desiredOffset);
        for (int i = 1; i < safe.Count; i++)
        {
            var item = safe[i];
            double value = greedy ? item.Delay : Math.Abs(Landing(item.Delay).Error - desiredOffset);
            if (value < selectedValue || (value == selectedValue && item.Error < selected.Error))
            {
                selected = item;
                selectedValue = value;
            }
        }
        ReleaseDelay = selected.Delay;
        double landingError = selected.Error;
        double releaseTime = age + leadCenter + ReleaseDelay;
        double durationAfter = Landing(ReleaseDelay).Duration;
        double velocity = JengaPlayerSupport.Velocity(birdX, 1.6, releaseTime);
        double targetVelocity = JengaPlayerSupport.Velocity(towerX, Math.PI / 2, releaseTime + durationAfter + contactClockStep);
        Prediction = new JengaPrediction(
            scale, durationAfter, (errorX, errorY, errorTower),
            [birdX, birdY, towerX], observedAt, now, carried, tower,
            ReleaseDelay, velocity - targetVelocity, landingError, timingUncertainty,
            flightUncertainty, (-flightEarly, flightUncertainty), landingMargin,
            shortObservation, Landing(ReleaseDelay).Error, desiredOffset, HandoffDirection,
            targetVelocity, greedy, measuredContact, contactTop);
        return true;
    }
}
