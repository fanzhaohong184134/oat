using System;
using dsat_cal.Shared.Vision;

namespace dsat_cal.Vision.Regression
{
    /// <summary>临时诊断：逐个验证基础构件，定位算法问题。</summary>
    internal static class DebugProbe
    {
        public static void Run()
        {
            Console.WriteLine("--- Jacobi 特征分解自检 ---");
            var A = new double[,]
            {
                { 4.0, 1.0, 0.0 },
                { 1.0, 3.0, 0.5 },
                { 0.0, 0.5, 2.0 }
            };
            Linalg.JacobiEigen(A, out double[] vals, out double[,] vecs);
            for (int j = 0; j < 3; j++)
            {
                Console.WriteLine("  λ{0} = {1:F6}", j, vals[j]);
                // 检查 A·v = λ·v
                var v = new[] { vecs[0, j], vecs[1, j], vecs[2, j] };
                var Av = Linalg.MulVec(A, v);
                double err = 0;
                for (int i = 0; i < 3; i++)
                {
                    double d = Av[i] - vals[j] * v[i];
                    err += d * d;
                }
                Console.WriteLine("       残差 |Av−λv| = {0:E3}", Math.Sqrt(err));
            }
            Console.WriteLine();

            Console.WriteLine("--- Rodrigues 往返 ---");
            var rv = new[] { 0.3, -0.5, 0.15 };
            var R = CameraModel.Rodrigues(rv);
            var rv2 = CameraModel.RodriguesInv(R);
            Console.WriteLine("  原 = [{0:F6}, {1:F6}, {2:F6}]", rv[0], rv[1], rv[2]);
            Console.WriteLine("  逆 = [{0:F6}, {1:F6}, {2:F6}]", rv2[0], rv2[1], rv2[2]);
            Console.WriteLine("  R = ");
            Console.WriteLine(PnpSolver.Format3x3(R));
            Console.WriteLine();

            Console.WriteLine("--- 极分解（近正交）---");
            // 构造一个接近正交但带扰动的矩阵
            var Rp = CameraModel.Rodrigues(new[] { 0.2, 0.1, -0.3 });
            Rp[0, 0] += 0.05; Rp[1, 2] -= 0.03;
            var Ro = CallOrtho(Rp);
            Console.WriteLine("  扰动前:");
            Console.WriteLine(PnpSolver.Format3x3(Rp));
            Console.WriteLine("  正交化后:");
            Console.WriteLine(PnpSolver.Format3x3(Ro));
            Console.WriteLine();

            Console.WriteLine("--- PnP DLT 初值诊断 ---");
            var k = new CameraIntrinsics { Fx = 2200, Fy = 2190, Cx = 1224, Cy = 1024 };
            var Rt = CameraModel.Rodrigues(new[] { 0.12, -0.25, 0.33 });
            var tt = new[] { -35.0, 22.0, 620.0 };
            var obj = new System.Collections.Generic.List<double[]>();
            var rnd = new Random(20240101);
            for (int i = 0; i < 40; i++)
                obj.Add(new[]
                {
                    (rnd.NextDouble() - 0.5) * 240.0,
                    (rnd.NextDouble() - 0.5) * 180.0,
                    (rnd.NextDouble() - 0.5) * 8.0
                });
            var img = new System.Collections.Generic.List<double[]>();
            foreach (var p in obj)
            {
                CameraModel.Project(p, Rt, tt, k, out double u, out double v);
                img.Add(new[] { u, v });
            }

            var solver = new PnpSolver();
            var res = solver.Solve(obj, img, k);
            Console.WriteLine("  " + res.Message);
            if (res.Ok)
            {
                Console.WriteLine("  解出 R:");
                Console.WriteLine(PnpSolver.Format3x3(res.R));
                Console.WriteLine("  真值 R:");
                Console.WriteLine(PnpSolver.Format3x3(Rt));
                Console.WriteLine("  解出 t = [{0:F3}, {1:F3}, {2:F3}]", res.Tvec[0], res.Tvec[1], res.Tvec[2]);
                Console.WriteLine("  真值 t = [{0:F3}, {1:F3}, {2:F3}]", tt[0], tt[1], tt[2]);
            }

            Console.WriteLine();
            Console.WriteLine("--- LM 收敛性探针（从真值出发，看一步后 cost 是否下降）---");
            var R0 = CameraModel.Rodrigues(new[] { 0.12, -0.25, 0.33 });
            var rv0 = CameraModel.RodriguesInv(R0);
            var pv = new[] { rv0[0], rv0[1], rv0[2], -35.0, 22.0, 620.0 };

            double cost0 = CallCost(obj, img, k, pv);
            Console.WriteLine("  初始 cost = {0:E6}", cost0);

            int n2 = obj.Count, np = 6;
            var J = new double[2 * n2, np];
            var resv = new double[2 * n2];
            CallResiduals(obj, img, k, pv, resv);
            for (int j = 0; j < np; j++)
            {
                double h = 1e-7 * Math.Max(1.0, Math.Abs(pv[j]));
                var pp = (double[])pv.Clone(); pp[j] += h;
                var rp = new double[2 * n2];
                CallResiduals(obj, img, k, pp, rp);
                for (int i = 0; i < 2 * n2; i++) J[i, j] = (rp[i] - resv[i]) / h;
            }
            Console.WriteLine("  J 抽样（残差行 0..2，列 0..5）:");
            for (int i = 0; i < 3; i++)
            {
                Console.Write("   ");
                for (int j = 0; j < np; j++) Console.Write("{0,15:E3}", J[i, j]);
                Console.WriteLine();
            }
            var jtj = new double[np, np];
            var jtr = new double[np];
            for (int a = 0; a < np; a++)
            {
                for (int b = a; b < np; b++)
                {
                    double s = 0;
                    for (int i = 0; i < 2 * n2; i++) s += J[i, a] * J[i, b];
                    jtj[a, b] = s; jtj[b, a] = s;
                }
                double s2 = 0;
                for (int i = 0; i < 2 * n2; i++) s2 += J[i, a] * resv[i];
                jtr[a] = s2;
            }
            Console.Write("  JᵀJ 对角:");
            for (int a = 0; a < np; a++) Console.Write(" {0:E3}", jtj[a, a]);
            Console.WriteLine();
            Console.Write("  Jᵀr      :");
            for (int a = 0; a < np; a++) Console.Write(" {0:E3}", jtr[a]);
            Console.WriteLine();
            var rhs = new double[np];
            for (int a = 0; a < np; a++) rhs[a] = -jtr[a];
            var delta = Linalg.Solve(jtj, rhs);
            if (delta == null) Console.WriteLine("  delta = null（正规方程奇异）");
            else
            {
                Console.Write("  delta    :");
                for (int a = 0; a < np; a++) Console.Write(" {0:E3}", delta[a]);
                Console.WriteLine();
                var pn2 = new double[np];
                for (int a = 0; a < np; a++) pn2[a] = pv[a] + delta[a];
                double c1 = CallCost(obj, img, k, pn2);
                Console.WriteLine("  一步后 cost = {0:E6}  (应远小于初始 {1:E6})", c1, cost0);
            }
        }

        private static double CallCost(System.Collections.Generic.IList<double[]> obj,
                                      System.Collections.Generic.IList<double[]> img,
                                      CameraIntrinsics k, double[] p)
        {
            var R = CameraModel.Rodrigues(new[] { p[0], p[1], p[2] });
            var t = new[] { p[3], p[4], p[5] };
            double c = 0;
            for (int i = 0; i < obj.Count; i++)
            {
                CameraModel.Project(obj[i], R, t, k, out double u, out double v);
                double du = img[i][0] - u, dv = img[i][1] - v;
                c += du * du + dv * dv;
            }
            return 0.5 * c;
        }

        private static void CallResiduals(System.Collections.Generic.IList<double[]> obj,
                                          System.Collections.Generic.IList<double[]> img,
                                          CameraIntrinsics k, double[] p, double[] res)
        {
            var R = CameraModel.Rodrigues(new[] { p[0], p[1], p[2] });
            var t = new[] { p[3], p[4], p[5] };
            for (int i = 0; i < obj.Count; i++)
            {
                CameraModel.Project(obj[i], R, t, k, out double u, out double v);
                res[2 * i] = img[i][0] - u;
                res[2 * i + 1] = img[i][1] - v;
            }
        }

        private static double[,] CallOrtho(double[,] R)
        {
            var m = Linalg.Mul(Linalg.Transpose(R), R);
            Linalg.JacobiEigen(m, out double[] vals, out double[,] vecs);
            var tmp = Linalg.Mul(R, vecs);
            for (int j = 0; j < 3; j++)
            {
                double v = vals[j];
                double s = v > 1e-18 ? 1.0 / Math.Sqrt(v) : 0.0;
                for (int i = 0; i < 3; i++) tmp[i, j] *= s;
            }
            var result = Linalg.Mul(tmp, Linalg.Transpose(vecs));
            if (Linalg.Det3(result) < 0)
                for (int i = 0; i < 3; i++) result[i, 2] = -result[i, 2];
            return result;
        }
    }
}
