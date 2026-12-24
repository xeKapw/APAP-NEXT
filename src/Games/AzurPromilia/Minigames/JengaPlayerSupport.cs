namespace Apap.Games.AzurPromilia.Minigames;

/// <summary>JengaPlayer.update 的完整预测快照；坐标是 1920×1080 归一化像素，时间单位是秒。</summary>
public sealed record JengaPrediction(
    double Scale, double FlightTime, (double ErrorX, double ErrorY, double ErrorTower) FitErrors,
    double[][] Coefficients, double At, double Now, JengaPiece Held, JengaPiece Target,
    double Delay, double RelativeVelocity, double LandingError, double TimingUncertainty,
    double FlightUncertainty, (double Low, double High) FlightInterval, double LandingMargin,
    bool ShortObservation, double NominalOffset, double DesiredOffset, double? HandoffDirection,
    double TargetVelocity, bool Greedy, bool MeasuredContact, double ContactTop);

public sealed record JengaRouteDebug(double CurrentScore, double CurrentDelay, double CurrentError,
    double CurrentBound, double AlternativeScore, double AlternativeDelay, double AlternativeError,
    double AlternativeBound);

/// <summary>JengaPlayer 的纯数值支撑：谐波最小二乘、状态值/速度、端面几何与原生重力下落时长。</summary>
internal static class JengaPlayerSupport
{
    public static double GoodMargin(string carriedKind, string towerKind, double scale)
    {
        // 较小端面面积一半的保守水平边界。
        (double Width, double Depth, double? Offset) a = Face(carriedKind, (0.36, 0.40, null));
        (double Width, double Depth, double? Offset) b = Face(towerKind, (0.36, 0.40, null));
        // 提取中心范围为 0 到 -0.041。未知形状保留较宽的分离余量，不假定 Z 完全对齐。
        double separation = a.Offset != null && b.Offset != null ? Math.Abs(a.Offset.Value - b.Offset.Value) : 0.045;
        double depthOverlap = Math.Min(a.Depth, Math.Min(b.Depth, (a.Depth + b.Depth) / 2 - separation));
        double requiredOverlap = 0.5 * Math.Min(a.Width * a.Depth, b.Width * b.Depth) / depthOverlap;
        // 给原生塔的小倾角留出投影余量。
        return Math.Max(0.0, (a.Width + b.Width) / 2 - requiredOverlap) * scale * 0.98;
    }

    internal static (double Width, double Depth, double? Offset) Face(string kind,
        (double Width, double Depth, double? Offset)? fallback = null) => kind switch
    {
        "monkey" => (0.40, 0.43, -0.01),
        "owl" => (0.40, 0.42, -0.041),
        "rabbit" => (0.36, 0.40, -0.01),
        _ => fallback ?? (0.36, 0.40, null),
    };

    internal static (double[] Coeff, double Error) Harmonic(double[,] points, int column, double omega)
    {
        int n = points.GetLength(0);
        double last = points[n - 1, 0];
        var design = new double[n, 3];
        var values = new double[n];
        for (int i = 0; i < n; i++)
        {
            double t = points[i, 0] - last;
            design[i, 0] = 1;
            design[i, 1] = Math.Sin(omega * t);
            design[i, 2] = Math.Cos(omega * t);
            values[i] = points[i, column];
        }
        double[] coeff = JengaMath.LeastSquares(design, values);
        // 限制单帧模板抖动与固定更新抖动的影响。
        for (int iteration = 0; iteration < 3; iteration++)
        {
            var weights = new double[n];
            for (int i = 0; i < n; i++)
            {
                double residual = Math.Abs(Dot(design, i, coeff) - values[i]);
                weights[i] = Math.Min(1, 3 / Math.Max(residual, 0.1));
            }
            var weightedDesign = new double[n, 3];
            var weightedValues = new double[n];
            for (int i = 0; i < n; i++)
            {
                for (int l = 0; l < 3; l++) weightedDesign[i, l] = design[i, l] * weights[i];
                weightedValues[i] = values[i] * weights[i];
            }
            coeff = JengaMath.LeastSquares(weightedDesign, weightedValues);
        }
        var absolute = new double[n];
        for (int i = 0; i < n; i++) absolute[i] = Math.Abs(Dot(design, i, coeff) - values[i]);
        return (coeff, JengaMath.Quantile(absolute, 0.9));
    }

    internal static double Dot(double[,] design, int row, double[] coeff) =>
        design[row, 0] * coeff[0] + design[row, 1] * coeff[1] + design[row, 2] * coeff[2];

    internal static double Value(double[] coeff, double omega, double t) =>
        coeff[0] + coeff[1] * Math.Sin(omega * t) + coeff[2] * Math.Cos(omega * t);

    internal static double Velocity(double[] coeff, double omega, double t) =>
        omega * (coeff[1] * Math.Cos(omega * t) - coeff[2] * Math.Sin(omega * t));

    public static double FallDuration(double gap, double pixelsPerUnit)
    {
        // 原生 FixedUpdate 先改速度再走物理步。解这条分段线性下落，包括最后不足一步的位移。
        double distance = Math.Max(0.0, gap / pixelsPerUnit);
        double step = 1.0 / 30, gravity = 49.05, terminal = 10.0;
        int acceleratingSteps = (int)Math.Floor(terminal / (gravity * step));
        double acceleratingDistance = gravity * step * step * acceleratingSteps * (acceleratingSteps + 1) / 2;
        if (distance >= acceleratingDistance)
            return acceleratingSteps * step + (distance - acceleratingDistance) / terminal;
        int steps = Math.Max(1, (int)Math.Ceiling((Math.Sqrt(1 + 8 * distance / (gravity * step * step)) - 1) / 2));
        double before = gravity * step * step * (steps - 1) * steps / 2;
        return (steps - 1) * step + (distance - before) / (gravity * steps * step);
    }
}
