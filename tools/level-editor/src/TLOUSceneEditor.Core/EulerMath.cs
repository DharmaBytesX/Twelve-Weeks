using System;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public static class EulerMath
{
	public static Quaternion EulerDegreesToQuaternion(Vector3 eulerDegrees)
	{
		double num = (double)eulerDegrees.X * Math.PI / 180.0;
		double num2 = (double)eulerDegrees.Y * Math.PI / 180.0;
		double num3 = (double)eulerDegrees.Z * Math.PI / 180.0;
		double num4 = Math.Cos(num / 2.0);
		double num5 = Math.Sin(num / 2.0);
		double num6 = Math.Cos(num2 / 2.0);
		double num7 = Math.Sin(num2 / 2.0);
		double num8 = Math.Cos(num3 / 2.0);
		double num9 = Math.Sin(num3 / 2.0);
		double num10 = num4 * num6 * num8 + num5 * num7 * num9;
		double num11 = num5 * num6 * num8 - num4 * num7 * num9;
		double num12 = num4 * num7 * num8 + num5 * num6 * num9;
		double num13 = num4 * num6 * num9 - num5 * num7 * num8;
		return new Quaternion((float)num11, (float)num12, (float)num13, (float)num10);
	}

	public static Vector3 QuaternionToEulerDegrees(Quaternion q)
	{
		double y = 2.0 * ((double)q.W * (double)q.X + (double)q.Y * (double)q.Z);
		double x = 1.0 - 2.0 * ((double)q.X * (double)q.X + (double)q.Y * (double)q.Y);
		double num = Math.Atan2(y, x);
		double num2 = 2.0 * ((double)q.W * (double)q.Y - (double)q.Z * (double)q.X);
		double num3 = ((Math.Abs(num2) >= 1.0) ? Math.CopySign(Math.PI / 2.0, num2) : Math.Asin(num2));
		double y2 = 2.0 * ((double)q.W * (double)q.Z + (double)q.X * (double)q.Y);
		double x2 = 1.0 - 2.0 * ((double)q.Y * (double)q.Y + (double)q.Z * (double)q.Z);
		return new Vector3(z: (float)(Math.Atan2(y2, x2) * 180.0 / Math.PI), x: (float)(num * 180.0 / Math.PI), y: (float)(num3 * 180.0 / Math.PI));
	}
}
