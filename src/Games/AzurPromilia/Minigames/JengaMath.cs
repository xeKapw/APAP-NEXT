namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>
/// 祖赞卡之梯纯数值工具（无 OpenCV/框架依赖）：对应 Python numpy 的最小二乘、分位数、相位拟合。
/// 所有时间单位为秒，位移单位为 1920×1080 归一化像素。
/// 数值上以正规方程的对称特征分解替代 np.linalg.lstsq/pinv 的 SVD；满秩数据与 lstsq 一致，
/// 秩亏时给出最小范数解（与 pinv 一致）。
/// </summary>
internal static class JengaMath
{
    private static double WrapPi(double value)
    {
        double twoPi = 2 * Math.PI;
        double wrapped = (value + Math.PI) % twoPi;
        if (wrapped < 0) wrapped += twoPi;
        return wrapped - Math.PI;
    }

    private static (double[] Values, double[,] Vectors) SymmetricEigen(double[,] source)
    {
        int n = source.GetLength(0);
        var a = (double[,])source.Clone();
        var vectors = new double[n, n];
        for (int i = 0; i < n; i++) vectors[i, i] = 1;
        for (int iteration = 0; iteration < 48; iteration++)
        {
            int p = 0, q = 1;
            double largest = 0, scale = 0;
            for (int i = 0; i < n; i++)
            {
                scale = Math.Max(scale, Math.Abs(a[i, i]));
                for (int j = i + 1; j < n; j++)
                {
                    double off = Math.Abs(a[i, j]);
                    if (off > largest) { largest = off; p = i; q = j; }
                }
            }
            if (largest <= 1e-15 * Math.Max(1.0, scale)) break;
            double app = a[p, p], aqq = a[q, q], apq = a[p, q];
            double tau = (aqq - app) / (2 * apq);
            double t = (tau >= 0 ? 1 : -1) / (Math.Abs(tau) + Math.Sqrt(1 + tau * tau));
            double c = 1 / Math.Sqrt(1 + t * t), s = t * c;
            for (int k = 0; k < n; k++)
            {
                double akp = a[k, p], akq = a[k, q];
                a[k, p] = c * akp - s * akq;
                a[k, q] = s * akp + c * akq;
            }
            for (int k = 0; k < n; k++)
            {
                double apk = a[p, k], aqk = a[q, k];
                a[p, k] = c * apk - s * aqk;
                a[q, k] = s * apk + c * aqk;
            }
            for (int k = 0; k < n; k++)
            {
                double vkp = vectors[k, p], vkq = vectors[k, q];
                vectors[k, p] = c * vkp - s * vkq;
                vectors[k, q] = s * vkp + c * vkq;
            }
        }
        var values = new double[n];
        for (int i = 0; i < n; i++) values[i] = a[i, i];
        return (values, vectors);
    }

    private static (double[] Values, double[,] Vectors) EigenOfNormal(double[,] design)
    {
        int rows = design.GetLength(0), columns = design.GetLength(1);
        var ata = new double[columns, columns];
        for (int i = 0; i < rows; i++)
            for (int a = 0; a < columns; a++)
                for (int b = 0; b < columns; b++)
                    ata[a, b] += design[i, a] * design[i, b];
        return SymmetricEigen(ata);
    }

    /// <summary>np.linalg.lstsq(design, values, rcond=None) 的等价最小二乘（最小范数）解。</summary>
    public static double[] LeastSquares(double[,] design, double[] values)
    {
        int rows = design.GetLength(0), columns = design.GetLength(1);
        var result = new double[columns];
        if (rows == 0) return result;
        var (eigenvalues, vectors) = EigenOfNormal(design);
        double largest = 0;
        foreach (double value in eigenvalues) largest = Math.Max(largest, value);
        double tolerance = largest * 1e-14;
        for (int j = 0; j < columns; j++)
        {
            double eigen = eigenvalues[j];
            if (eigen <= tolerance) continue;
            double dot = 0;
            for (int i = 0; i < rows; i++)
            {
                double projected = 0;
                for (int l = 0; l < columns; l++) projected += design[i, l] * vectors[l, j];
                dot += projected * values[i];
            }
            double factor = dot / eigen;
            for (int l = 0; l < columns; l++) result[l] += vectors[l, j] * factor;
        }
        return result;
    }

    /// <summary>np.linalg.pinv(design) 的等价伪逆；返回 columns×rows。</summary>
    public static double[,] PseudoInverse(double[,] design)
    {
        int rows = design.GetLength(0), columns = design.GetLength(1);
        var inverse = new double[columns, rows];
        if (rows == 0) return inverse;
        var (eigenvalues, vectors) = EigenOfNormal(design);
        double largest = 0;
        foreach (double value in eigenvalues) largest = Math.Max(largest, value);
        for (int j = 0; j < columns; j++)
        {
            double eigen = eigenvalues[j];
            if (eigen <= largest * 1e-14) continue;
            var projected = new double[rows];
            for (int i = 0; i < rows; i++)
                for (int l = 0; l < columns; l++)
                    projected[i] += design[i, l] * vectors[l, j];
            for (int l = 0; l < columns; l++)
                for (int i = 0; i < rows; i++)
                    inverse[l, i] += vectors[l, j] * projected[i] / eigen;
        }
        return inverse;
    }

    public static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);

    public static double Quantile(IReadOnlyList<double> values, double q)
    {
        int count = values.Count;
        if (count == 0) return double.NaN;
        double[] sorted = values.OrderBy(v => v).ToArray();
        double position = (count - 1) * q;
        int low = (int)Math.Floor(position), high = (int)Math.Ceiling(position);
        double fraction = position - low;
        return sorted[low] * (1 - fraction) + sorted[high] * fraction;
    }

    public static double Median(IReadOnlyList<double> values) => Quantile(values, 0.5);

    public static double Range(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        double min = values[0], max = values[0];
        foreach (double value in values) { min = Math.Min(min, value); max = Math.Max(max, value); }
        return max - min;
    }

    public static double[] Linspace(double start, double stop, int count)
    {
        var result = new double[count];
        if (count == 1) { result[0] = start; return result; }
        double step = (stop - start) / (count - 1);
        for (int i = 0; i < count; i++) result[i] = start + i * step;
        return result;
    }

    /// <summary>np.arange(start, stop, step)：取 [start, stop) 且按左闭右开生成。</summary>
    public static double[] Arange(double start, double stop, double step)
    {
        var values = new List<double>();
        for (int i = 0; ; i++)
        {
            double value = start + i * step;
            if (value >= stop - 1e-12) break;
            values.Add(value);
            if (values.Count > 1_000_000) break;
        }
        return values.ToArray();
    }

    /// <summary>np.unwrap(values)：相邻差超过 ±π 时补回 2π 的整数倍。</summary>
    public static double[] Unwrap(double[] values)
    {
        var result = new double[values.Length];
        if (values.Length == 0) return result;
        result[0] = values[0];
        for (int i = 1; i < values.Length; i++)
        {
            double difference = values[i] - values[i - 1];
            double wrapped = difference % (2 * Math.PI);
            if (wrapped > Math.PI) difference -= 2 * Math.PI;
            else if (wrapped < -Math.PI) difference += 2 * Math.PI;
            result[i] = result[i - 1] + difference;
        }
        return result;
    }

    /// <summary>
    /// _fit_figure_eight_phase：用原生 1.6 rad/s 时钟初始化横向相位，再按用垂直项与否做空间拟合。
    /// points 列为 [time, x, y]；horizontal_geometry 为已测得的 (center, amplitude)。
    /// </summary>
    public static (double[] Fitted, (double Cx, double Amplitude, double Cy, double Vertical) Geometry, double[] Residual)
        FitFigureEightPhase(double[,] points, (double Cx, double Amplitude)? horizontalGeometry = null,
            bool useVertical = true)
    {
        int n = points.GetLength(0);
        var times = new double[n];
        var xs = new double[n];
        var ys = new double[n];
        for (int i = 0; i < n; i++) { times[i] = points[i, 0]; xs[i] = points[i, 1]; ys[i] = points[i, 2]; }
        var relative = new double[n];
        for (int i = 0; i < n; i++) relative[i] = times[i] - times[0];
        // 整体遮挡可能隐藏整个折返点；观测 min/max 会低估半径并让几何拟合卡在错误分支。
        // 先用原生时钟初始化，再逐个相位做空间细化。
        var design = new double[n, 3];
        for (int i = 0; i < n; i++)
        {
            design[i, 0] = 1;
            design[i, 1] = Math.Sin(1.6 * relative[i]);
            design[i, 2] = Math.Cos(1.6 * relative[i]);
        }
        double[] coeff = LeastSquares(design, xs);
        double cx = coeff[0], amplitude = Hypot(coeff[1], coeff[2]);
        double cy = (Quantile(ys, 0.005) + Quantile(ys, 0.995)) / 2;
        double vertical = amplitude * 0.32;
        const int phaseCount = 1024;
        var phase = new double[phaseCount];
        var s1 = new double[phaseCount];
        var s2 = new double[phaseCount];
        for (int j = 0; j < phaseCount; j++)
        {
            phase[j] = -Math.PI + j * (2 * Math.PI / phaseCount);
            s1[j] = Math.Sin(phase[j]);
            s2[j] = Math.Sin(2 * phase[j]);
        }
        var fitted = new double[n];
        for (int i = 0; i < n; i++) fitted[i] = 1.6 * relative[i] + Math.Atan2(coeff[2], coeff[1]);
        if (horizontalGeometry is { } known)
        {
            cx = known.Cx;
            amplitude = known.Amplitude;
            vertical = amplitude * 0.32;
            int bestPhase = 0;
            double bestCost = double.PositiveInfinity;
            for (int j = 0; j < phaseCount; j++)
            {
                double phaseCost = 0;
                for (int i = 0; i < n; i++)
                {
                    double delta = cx + amplitude * Math.Sin(1.6 * relative[i] + phase[j]) - xs[i];
                    phaseCost += delta * delta;
                }
                if (phaseCost < bestCost) { bestCost = phaseCost; bestPhase = j; }
            }
            for (int i = 0; i < n; i++) fitted[i] = 1.6 * relative[i] + phase[bestPhase];
            // 相机跟随每个新塔层；横向轨道保持不变时，垂直中心也必须重新测量。
            var yOffset = new double[n];
            for (int i = 0; i < n; i++) yOffset[i] = ys[i] + vertical * Math.Sin(2 * fitted[i]);
            cy = Median(yOffset);
        }
        var cost = new double[n, phaseCount];
        for (int iteration = 0; iteration < 6; iteration++)
        {
            if (!useVertical)
            {
                // 两条反正弦分支精确解横向位置；沿用原生时钟的分支，不必为每个样本搜索 1024 个角度。
                for (int i = 0; i < n; i++)
                {
                    double first = Math.Asin(Math.Clamp((xs[i] - cx) / Math.Max(amplitude, 1e-6), -1.0, 1.0));
                    double second = Math.PI - first;
                    double a = WrapPi(first - fitted[i]);
                    double b = WrapPi(second - fitted[i]);
                    fitted[i] += Math.Clamp(Math.Abs(a) <= Math.Abs(b) ? a : b, -0.45, 0.45);
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < phaseCount; j++)
                    {
                        double dx = cx + amplitude * s1[j] - xs[i];
                        double dy = cy - vertical * s2[j] - ys[i];
                        double angular = WrapPi(phase[j] - fitted[i]);
                        cost[i, j] = dx * dx + dy * dy + (Math.Abs(angular) < 0.45 ? 0 : 1e8);
                    }
                }
                var indices = new int[n];
                var chosen = new double[n];
                for (int i = 0; i < n; i++)
                {
                    int best = 0;
                    double bestCost = cost[i, 0];
                    for (int j = 1; j < phaseCount; j++)
                        if (cost[i, j] < bestCost) { bestCost = cost[i, j]; best = j; }
                    indices[i] = best;
                    chosen[i] = phase[best];
                }
                fitted = Unwrap(chosen);
                for (int i = 1; i < n; i++)
                {
                    double dt = times[i] - times[i - 1];
                    if (Math.Abs(fitted[i] - fitted[i - 1] - 1.6 * dt) > 1)
                    {
                        double expected = fitted[i - 1] + 1.6 * dt;
                        int best = 0;
                        double bestCost = double.PositiveInfinity;
                        for (int j = 0; j < phaseCount; j++)
                        {
                            double angle = Math.Atan2(Math.Sin(phase[j] - expected), Math.Cos(phase[j] - expected));
                            if (Math.Abs(angle) >= 0.5) continue;
                            if (cost[i, j] < bestCost) { bestCost = cost[i, j]; best = j; }
                        }
                        indices[i] = best;
                        double selected = phase[best];
                        fitted[i] = expected + Math.Atan2(Math.Sin(selected - expected), Math.Cos(selected - expected));
                    }
                }
            }
            for (int step = 0; step < 2; step++)
            {
                for (int i = 0; i < n; i++)
                {
                    double dx = cx + amplitude * Math.Sin(fitted[i]) - xs[i];
                    double dy = cy - vertical * Math.Sin(2 * fitted[i]) - ys[i];
                    double vx = amplitude * Math.Cos(fitted[i]);
                    double vy = -2 * vertical * Math.Cos(2 * fitted[i]);
                    if (!useVertical) { dy = 0; vy = 0; }
                    fitted[i] -= Math.Clamp((dx * vx + dy * vy) / Math.Max(vx * vx + vy * vy, 1e-6), -0.01, 0.01);
                }
            }
            var linear = new double[n, 2];
            for (int i = 0; i < n; i++) { linear[i, 0] = 1; linear[i, 1] = Math.Sin(fitted[i]); }
            if (horizontalGeometry == null)
            {
                double[] solved = LeastSquares(linear, xs);
                cx = solved[0];
                amplitude = solved[1];
            }
            else
            {
                cx = horizontalGeometry.Value.Cx;
                amplitude = horizontalGeometry.Value.Amplitude;
            }
            vertical = 0.32 * amplitude;
            var offsets = new double[n];
            for (int i = 0; i < n; i++) offsets[i] = ys[i] + vertical * Math.Sin(2 * fitted[i]);
            cy = Median(offsets);
        }
        var residual = new double[n];
        for (int i = 0; i < n; i++)
            residual[i] = Hypot(cx + amplitude * Math.Sin(fitted[i]) - xs[i],
                cy - vertical * Math.Sin(2 * fitted[i]) - ys[i]);
        return (fitted, (cx, amplitude, cy, vertical), residual);
    }
}
