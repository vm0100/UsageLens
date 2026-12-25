namespace UsageLens.Core.Analytics;

public sealed record FitGridPoint(double X, double Fit, double CiLow, double CiHigh);

public sealed record StepRegressionResult(
    double Mean,
    double Slope,
    double Intercept,
    double R,
    double R2,
    IReadOnlyList<FitGridPoint> Grid);

/// <summary>
/// OLS 线性回归 + 高斯局部加权回归 (LOESS) 及 95% 置信带计算。
/// 使用网格插值残差与有序窗口截断，将大样本复杂度从 O(n²) 降至 O(gridSize · n)。
/// </summary>
public static class StepRegressionMath
{
    public static StepRegressionResult Compute(
        IReadOnlyList<double> xs,
        IReadOnlyList<double> ys,
        double minVal = 0.0,
        double maxVal = double.PositiveInfinity,
        int gridSize = 48,
        double span = 0.45)
    {
        var n = Math.Min(xs.Count, ys.Count);
        if (n == 0)
        {
            return new StepRegressionResult(0, 0, 0, 0, 0, []);
        }

        var xArr = xs as double[] ?? CopyToArray(xs, n);
        var yArr = ys as double[] ?? CopyToArray(ys, n);

        double sumX = 0, sumY = 0;
        var xMin = xArr[0];
        var xMax = xArr[0];
        var isMonotonic = true;

        for (var i = 0; i < n; i++)
        {
            var xi = xArr[i];
            sumX += xi;
            sumY += yArr[i];
            if (xi < xMin) xMin = xi;
            if (xi > xMax) xMax = xi;
            if (i > 0 && xi < xArr[i - 1]) isMonotonic = false;
        }

        var meanX = sumX / n;
        var meanY = sumY / n;

        if (n == 1)
        {
            var v = Clamp(yArr[0], minVal, maxVal);
            return new StepRegressionResult(v, 0, v, 0, 0, [new FitGridPoint(xArr[0], v, v, v)]);
        }

        double sxx = 0, sxy = 0, syy = 0;
        for (var i = 0; i < n; i++)
        {
            var dx = xArr[i] - meanX;
            var dy = yArr[i] - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }

        var slope = sxx > 1e-12 ? sxy / sxx : 0;
        var intercept = meanY - slope * meanX;
        var r = sxx > 1e-12 && syy > 1e-12 ? Math.Clamp(sxy / Math.Sqrt(sxx * syy), -1.0, 1.0) : 0;
        var r2 = r * r;

        var xSpan = Math.Max(1e-6, xMax - xMin);
        var bandwidth = Math.Max(xSpan * Math.Clamp(span, 0.2, 1.0), xSpan / Math.Max(2, n) * 2.5);
        var count = Math.Max(2, gridSize);

        // 先在网格点计算 LOESS 曲线与有效样本量，仅 O(gridSize * n)
        var gridX = new double[count];
        var gridFit = new double[count];
        var gridEffN = new double[count];

        for (var g = 0; g < count; g++)
        {
            var gx = xMin + xSpan * g / (count - 1);
            gridX[g] = gx;
            if (n <= 5)
            {
                gridFit[g] = intercept + slope * gx;
                gridEffN[g] = n;
            }
            else
            {
                var (fit, effN) = EvalLoess(xArr, yArr, n, gx, bandwidth, isMonotonic);
                gridFit[g] = fit;
                gridEffN[g] = effN;
            }
        }

        // 用网格线性插值计算样本残差 rss（O(n)），消除大样本 O(n²) 瓶颈
        double rss = 0;
        var invStep = (count - 1) / xSpan;
        for (var i = 0; i < n; i++)
        {
            double fitI;
            if (n <= 5)
            {
                fitI = intercept + slope * xArr[i];
            }
            else
            {
                var pos = Math.Clamp((xArr[i] - xMin) * invStep, 0.0, count - 1);
                var idx = (int)pos;
                if (idx >= count - 1)
                {
                    fitI = gridFit[count - 1];
                }
                else
                {
                    var frac = pos - idx;
                    fitI = gridFit[idx] + (gridFit[idx + 1] - gridFit[idx]) * frac;
                }
            }

            var resid = yArr[i] - fitI;
            rss += resid * resid;
        }

        var df = Math.Max(1.0, n - (n <= 5 ? 2.0 : Math.Min(n - 1.0, 4.0)));
        var sigma = Math.Sqrt(rss / df);
        var tCrit = TCritical95(df);

        var grid = new FitGridPoint[count];
        for (var g = 0; g < count; g++)
        {
            var gx = gridX[g];
            var fit = gridFit[g];
            double se;
            if (n <= 5)
            {
                var dx = gx - meanX;
                var lev = sxx > 1e-12 ? (1.0 / n) + (dx * dx) / sxx : 1.0 / n;
                se = sigma * Math.Sqrt(Math.Max(0, lev));
            }
            else
            {
                se = sigma / Math.Sqrt(Math.Max(1.0, gridEffN[g]));
            }

            var half = tCrit * se;
            grid[g] = new FitGridPoint(
                gx,
                Clamp(fit, minVal, maxVal),
                Clamp(fit - half, minVal, maxVal),
                Clamp(fit + half, minVal, maxVal));
        }

        return new StepRegressionResult(meanY, slope, intercept, r, r2, grid);
    }

    private static (double Fit, double EffectiveN) EvalLoess(
        double[] xs,
        double[] ys,
        int n,
        double x0,
        double bandwidth,
        bool isMonotonic)
    {
        var start = 0;
        var end = n;
        var cutoff = bandwidth * 6.5; // exp(-0.5 * 6.5^2) < 1e-9

        if (isMonotonic)
        {
            start = LowerBound(xs, n, x0 - cutoff);
            end = UpperBound(xs, n, x0 + cutoff);
        }

        double sw = 0, sw2 = 0, swx = 0, swy = 0, swxx = 0, swxy = 0;
        var inv2h2 = 0.5 / (bandwidth * bandwidth);

        for (var i = start; i < end; i++)
        {
            var d = xs[i] - x0;
            var arg = d * d * inv2h2;
            if (arg > 20.8) // exp(-20.8) < 1e-9
            {
                continue;
            }

            var w = Math.Exp(-arg);
            var yi = ys[i];
            var wd = w * d;

            sw += w;
            sw2 += w * w;
            swx += wd;
            swy += w * yi;
            swxx += wd * d;
            swxy += wd * yi;
        }

        if (sw <= 1e-12)
        {
            return (0, 1);
        }

        var det = sw * swxx - swx * swx;
        var fit = Math.Abs(det) > 1e-12
            ? (swxx * swy - swx * swxy) / det
            : swy / sw;

        var effN = sw2 > 1e-12 ? (sw * sw) / sw2 : 1.0;
        return (fit, effN);
    }

    private static int LowerBound(double[] arr, int n, double target)
    {
        int lo = 0, hi = n;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (arr[mid] < target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static int UpperBound(double[] arr, int n, double target)
    {
        int lo = 0, hi = n;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (arr[mid] <= target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static double[] CopyToArray(IReadOnlyList<double> src, int n)
    {
        var arr = new double[n];
        for (var i = 0; i < n; i++)
        {
            arr[i] = src[i];
        }
        return arr;
    }

    private static double TCritical95(double df) => df switch
    {
        <= 2 => 4.303,
        <= 4 => 2.776,
        <= 8 => 2.306,
        <= 15 => 2.131,
        <= 30 => 2.042,
        _ => 1.96
    };

    private static double Clamp(double v, double minVal, double maxVal) =>
        double.IsFinite(v) ? Math.Clamp(v, minVal, maxVal) : minVal;
}
