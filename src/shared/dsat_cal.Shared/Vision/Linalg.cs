using System;

namespace dsat_cal.Shared.Vision
{
    /// <summary>
    /// 零依赖线性代数：稠密矩阵运算、LU 分解求逆、Cholesky、Jacobi 特征值分解。
    /// 相机标定（Zhang 法 / PnP）所需的基础数值设施，全部自包含，不依赖任何 native 库。
    /// 约定：矩阵为 double[,]，行优先索引 a[i,j]；列向量用 double[]。
    /// </summary>
    public static class Linalg
    {
        public const double Eps = 1e-12;

        /// <summary>创建 m×n 零矩阵。</summary>
        public static double[,] Zeros(int m, int n)
        {
            return new double[m, n];
        }

        /// <summary>创建 n×n 单位矩阵。</summary>
        public static double[,] Identity(int n)
        {
            var a = new double[n, n];
            for (int i = 0; i < n; i++) a[i, i] = 1.0;
            return a;
        }

        /// <summary>矩阵转置。</summary>
        public static double[,] Transpose(double[,] a)
        {
            int m = a.GetLength(0), n = a.GetLength(1);
            var t = new double[n, m];
            for (int i = 0; i < m; i++)
                for (int j = 0; j < n; j++)
                    t[j, i] = a[i, j];
            return t;
        }

        /// <summary>矩阵乘积 a·b。</summary>
        public static double[,] Mul(double[,] a, double[,] b)
        {
            int m = a.GetLength(0), k = a.GetLength(1);
            int n = b.GetLength(1);
            var c = new double[m, n];
            for (int i = 0; i < m; i++)
            {
                for (int p = 0; p < k; p++)
                {
                    double aip = a[i, p];
                    if (aip == 0.0) continue;
                    for (int j = 0; j < n; j++)
                        c[i, j] += aip * b[p, j];
                }
            }
            return c;
        }

        /// <summary>矩阵乘列向量 a·v。</summary>
        public static double[] MulVec(double[,] a, double[] v)
        {
            int m = a.GetLength(0), n = a.GetLength(1);
            var r = new double[m];
            for (int i = 0; i < m; i++)
            {
                double s = 0;
                for (int j = 0; j < n; j++) s += a[i, j] * v[j];
                r[i] = s;
            }
            return r;
        }

        /// <summary>向量点积。</summary>
        public static double Dot(double[] a, double[] b)
        {
            double s = 0;
            for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
            return s;
        }

        /// <summary>向量叉积 a×b。</summary>
        public static double[] Cross(double[] a, double[] b)
        {
            return new[]
            {
                a[1] * b[2] - a[2] * b[1],
                a[2] * b[0] - a[0] * b[2],
                a[0] * b[1] - a[1] * b[0]
            };
        }

        /// <summary>向量模长。</summary>
        public static double Norm(double[] a)
        {
            return Math.Sqrt(Dot(a, a));
        }

        /// <summary>向量归一化（零向量返回自身）。</summary>
        public static double[] Normalize(double[] a)
        {
            double n = Norm(a);
            if (n < Eps) return (double[])a.Clone();
            var r = new double[a.Length];
            for (int i = 0; i < a.Length; i++) r[i] = a[i] / n;
            return r;
        }

        /// <summary>3×3 矩阵转成扁平数组（行优先）。</summary>
        public static double[] ToRowMajor3x3(double[,] a)
        {
            return new[] { a[0, 0], a[0, 1], a[0, 2], a[1, 0], a[1, 1], a[1, 2], a[2, 0], a[2, 1], a[2, 2] };
        }

        /// <summary>3×3 矩阵的行列式。</summary>
        public static double Det3(double[,] a)
        {
            return a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1])
                 - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0])
                 + a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
        }

        /// <summary>3×3 矩阵求逆；奇异时返回 null。</summary>
        public static double[,] Inv3(double[,] a)
        {
            double det = Det3(a);
            if (Math.Abs(det) < 1e-18) return null;
            double inv = 1.0 / det;
            var r = new double[3, 3];
            r[0, 0] = (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) * inv;
            r[0, 1] = (a[0, 2] * a[2, 1] - a[0, 1] * a[2, 2]) * inv;
            r[0, 2] = (a[0, 1] * a[1, 2] - a[0, 2] * a[1, 1]) * inv;
            r[1, 0] = (a[1, 2] * a[2,  0] - a[1, 0] * a[2, 2]) * inv;
            r[1, 1] = (a[0, 0] * a[2, 2] - a[0, 2] * a[2, 0]) * inv;
            r[1, 2] = (a[0, 2] * a[1, 0] - a[0, 0] * a[1, 2]) * inv;
            r[2, 0] = (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]) * inv;
            r[2, 1] = (a[0, 1] * a[2, 0] - a[0, 0] * a[2, 1]) * inv;
            r[2, 2] = (a[0, 0] * a[1, 1] - a[0, 1] * a[1, 0]) * inv;
            return r;
        }

        /// <summary>3×3 矩阵乘列向量（就地展开，避免分配）。</summary>
        public static double[] MulVec3(double[,] a, double[] v)
        {
            return new[]
            {
                a[0, 0] * v[0] + a[0, 1] * v[1] + a[0, 2] * v[2],
                a[1, 0] * v[0] + a[1, 1] * v[1] + a[1, 2] * v[2],
                a[2, 0] * v[0] + a[2, 1] * v[1] + a[2, 2] * v[2]
            };
        }

        /// <summary>
        /// 用部分主元 LU 分解求解 A·x = b（A 为 n×n，b 为 n 维；返回 null 表示奇异）。
        /// </summary>
        public static double[] Solve(double[,] a, double[] b)
        {
            int n = a.GetLength(0);
            if (a.GetLength(1) != n) throw new ArgumentException("Solve 需要方阵");
            if (b.Length != n) throw new ArgumentException("Solve: 维度不匹配");

            var lu = (double[,])a.Clone();
            var x = (double[])b.Clone();
            var perm = new int[n];
            for (int i = 0; i < n; i++) perm[i] = i;

            for (int k = 0; k < n; k++)
            {
                int piv = k;
                double best = Math.Abs(lu[k, k]);
                for (int i = k + 1; i < n; i++)
                {
                    double v = Math.Abs(lu[i, k]);
                    if (v > best) { best = v; piv = i; }
                }
                if (best < 1e-18) return null;   // 奇异

                if (piv != k)
                {
                    for (int j = 0; j < n; j++) { double t = lu[k, j]; lu[k, j] = lu[piv, j]; lu[piv, j] = t; }
                    double tb = x[k]; x[k] = x[piv]; x[piv] = tb;
                }

                for (int i = k + 1; i < n; i++)
                {
                    double f = lu[i, k] / lu[k, k];
                    if (f == 0.0) continue;
                    lu[i, k] = 0.0;
                    for (int j = k + 1; j < n; j++) lu[i, j] -= f * lu[k, j];
                    x[i] -= f * x[k];
                }
            }

            // 回代
            for (int i = n - 1; i >= 0; i--)
            {
                double s = x[i];
                for (int j = i + 1; j < n; j++) s -= lu[i, j] * x[j];
                x[i] = s / lu[i, i];
            }
            return x;
        }

        /// <summary>
        /// 最小二乘：A(m×n)·x ≈ b(m)，返回长度 n 的解。用 QR 分解（Householder）。
        /// m ≥ n；A 秩亏时给出最小范数解。
        /// </summary>
        public static double[] LeastSquares(double[,] a, double[] b)
        {
            int m = a.GetLength(0), n = a.GetLength(1);
            if (b.Length != m) throw new ArgumentException("LeastSquares: 维度不匹配");
            if (m < n) throw new ArgumentException("LeastSquares: 需要 m >= n");

            var r = (double[,])a.Clone();
            var y = (double[])b.Clone();

            // Householder QR
            for (int k = 0; k < n; k++)
            {
                double norm = 0;
                for (int i = k; i < m; i++) norm += r[i, k] * r[i, k];
                norm = Math.Sqrt(norm);
                if (norm < 1e-15) continue;   // 该列退化

                double alpha = r[k, k] > 0 ? -norm : norm;
                var v = new double[m];
                for (int i = k; i < m; i++) v[i] = r[i, k];
                v[k] -= alpha;

                double vtv = 0;
                for (int i = k; i < m; i++) vtv += v[i] * v[i];
                if (vtv < 1e-24) continue;

                // A ← A − (2/vᵀv)·v(vᵀA)
                for (int j = k; j < n; j++)
                {
                    double s = 0;
                    for (int i = k; i < m; i++) s += v[i] * r[i, j];
                    s = 2.0 * s / vtv;
                    for (int i = k; i < m; i++) r[i, j] -= s * v[i];
                }
                // b ← b − (2/vᵀv)·v(vᵀb)
                double sb = 0;
                for (int i = k; i < m; i++) sb += v[i] * y[i];
                sb = 2.0 * sb / vtv;
                for (int i = k; i < m; i++) y[i] -= sb * v[i];
            }

            // 回代（上三角）
            var x = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double s = y[i];
                for (int j = i + 1; j < n; j++) s -= r[i, j] * x[j];
                double d = r[i, i];
                x[i] = Math.Abs(d) < 1e-15 ? 0.0 : s / d;
            }
            return x;
        }

        /// <summary>
        /// 对称正定矩阵的 Cholesky 分解 A = L·Lᵀ（下三角 L）。非正定时返回 null。
        /// </summary>
        public static double[,] Cholesky(double[,] a)
        {
            int n = a.GetLength(0);
            var l = new double[n, n];
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    double s = a[i, j];
                    for (int k = 0; k < j; k++) s -= l[i, k] * l[j, k];
                    if (i == j)
                    {
                        if (s <= 1e-18) return null;   // 非正定
                        l[i, j] = Math.Sqrt(s);
                    }
                    else
                    {
                        l[i, j] = s / l[j, j];
                    }
                }
            }
            return l;
        }

        /// <summary>
        /// 对称矩阵的 Jacobi 特征值分解。返回特征值（升序）与对应的特征向量（列）。
        /// </summary>
        public static void JacobiEigen(double[,] a, out double[] values, out double[,] vectors)
        {
            int n = a.GetLength(0);
            var m = (double[,])a.Clone();
            var v = Identity(n);

            for (int sweep = 0; sweep < 100; sweep++)
            {
                double off = 0;
                for (int i = 0; i < n; i++)
                    for (int j = i + 1; j < n; j++)
                        off += m[i, j] * m[i, j];
                if (off < 1e-30) break;

                for (int p = 0; p < n - 1; p++)
                {
                    for (int q = p + 1; q < n; q++)
                    {
                        if (Math.Abs(m[p, q]) < 1e-20) continue;

                        // 标准 Jacobi 旋转：消去 m[p][q]
                        double theta = (m[q, q] - m[p, p]) / (2.0 * m[p, q]);
                        double t = (theta >= 0 ? 1.0 : -1.0)
                                / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1.0));
                        double c = 1.0 / Math.Sqrt(t * t + 1.0);
                        double s = t * c;

                        double mpp = m[p, p], mqq = m[q, q], mpq = m[p, q];
                        m[p, p] = mpp - t * mpq;
                        m[q, q] = mqq + t * mpq;
                        m[p, q] = 0.0;
                        m[q, p] = 0.0;

                        for (int k = 0; k < n; k++)
                        {
                            if (k == p || k == q) continue;
                            double mkp = m[k, p], mkq = m[k, q];
                            double np = c * mkp - s * mkq;
                            double nq = s * mkp + c * mkq;
                            m[k, p] = np; m[p, k] = np;
                            m[k, q] = nq; m[q, k] = nq;
                        }

                        for (int k = 0; k < n; k++)
                        {
                            double vkp = v[k, p], vkq = v[k, q];
                            v[k, p] = c * vkp - s * vkq;
                            v[k, q] = s * vkp + c * vkq;
                        }
                    }
                }
            }

            values = new double[n];
            for (int i = 0; i < n; i++) values[i] = m[i, i];

            // 按特征值升序排序，同时重排特征向量列
            var vals = values;
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort(order, CompareByValue(vals));

            var sortedVals = new double[n];
            var sortedVecs = new double[n, n];
            for (int j = 0; j < n; j++)
            {
                sortedVals[j] = vals[order[j]];
                for (int i = 0; i < n; i++) sortedVecs[i, j] = v[i, order[j]];
            }
            values = sortedVals;
            vectors = sortedVecs;
        }

        /// <summary>把角度规范化到 (−180, 180]。</summary>
        public static double NormDeg(double a)
        {
            while (a > 180.0) a -= 360.0;
            while (a <= -180.0) a += 360.0;
            return a;
        }

        /// <summary>按特征值升序的索引比较器（供 Array.Sort 使用，避免捕获 out 参数）。</summary>
        private static Comparison<int> CompareByValue(double[] vals)
        {
            return delegate (int x, int y) { return vals[x].CompareTo(vals[y]); };
        }
    }
}
