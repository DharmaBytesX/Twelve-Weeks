using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Characters in a pose: the model of a look is drawn with the game's shaders, its points and surface directions are moved here
/// for every frame of the clip and sent to the program (message 13).</summary>
public sealed partial class GameView
{
	/// <summary>One piece of a character at rest, with the joints that move each point.</summary>
	private sealed class PosePiece
	{
		public Vector4[] P = Array.Empty<Vector4>(), N = Array.Empty<Vector4>(), T = Array.Empty<Vector4>();
		public ushort[] J = Array.Empty<ushort>();
		public float[] W = Array.Empty<float>();
		public float[] Out = Array.Empty<float>();
		public Vector4 Bound;
	}

	private sealed class PoseState
	{
		public Task<PosePiece[]?> Read = Task.FromResult<PosePiece[]?>(null);
		public StagePoses.Anim? Anim;
		public int Frame = int.MinValue;
		public Task<byte[]>? Work;   // the next frame, made in the background
		public bool Shown;
	}

	private readonly Dictionary<string, PoseState> _poses = new Dictionary<string, PoseState>(StringComparer.OrdinalIgnoreCase);

	/// <summary>Characters drawn in a pose now.</summary>
	public int LivePosed { get; private set; }

	/// <summary>A character in a pose. True = it is drawn with the game's shaders. Every character has its own copy of the model, so two can hold different poses.</summary>
	internal bool PlacePosed(object key, string own, string art, Matrix4x4 world, StagePoses.Skin skin, StagePoses.Anim? anim, int frame)
	{
		if (!Place(key, art, world, own))
		{
			return false;
		}
		string id = art + "|" + own;
		Model m = _models[id];
		if (!_poses.TryGetValue(id, out PoseState? st))
		{
			string dir = GameViewModels.Dir(art);
			_poses[id] = st = new PoseState { Read = Task.Run(() => ReadPose(dir, skin)) };
		}
		if (!st.Read.IsCompletedSuccessfully || st.Read.Result is not PosePiece[] pieces || pieces.Length != m.Count)
		{
			_want.RemoveAt(_want.Count - 1);   // the grey body stays until the real one can move
			return false;
		}
		if (st.Work is { IsCompleted: true } done)
		{
			st.Work = null;
			if (done.IsCompletedSuccessfully)
			{
				_later.Enqueue(done.Result);
				st.Shown = true;
			}
		}
		if (st.Work == null && (st.Frame != frame || !ReferenceEquals(st.Anim, anim)))
		{
			st.Frame = frame;
			st.Anim = anim;
			int first = m.First;
			st.Work = Task.Run(() => PoseMessage(pieces, first, anim, frame));
		}
		if (!st.Shown)
		{
			_want.RemoveAt(_want.Count - 1);
			return false;
		}
		LivePosed++;
		return true;
	}

	private static byte[] PoseMessage(PosePiece[] pieces, int first, StagePoses.Anim? anim, int frame)
	{
		Parallel.ForEach(pieces, p => Bend(p, anim, frame));
		int size = 4;
		foreach (PosePiece p in pieces)
		{
			size += 24 + 4 * p.Out.Length;
		}
		byte[] b = new byte[8 + size];
		Span<int> head = MemoryMarshal.Cast<byte, int>(b.AsSpan());
		head[0] = 13;
		head[1] = size;
		head[2] = pieces.Length;
		int at = 12;
		for (int i = 0; i < pieces.Length; i++)
		{
			PosePiece p = pieces[i];
			Span<byte> o = b.AsSpan(at);
			MemoryMarshal.Write(o, first + i);
			MemoryMarshal.Write(o[4..], p.P.Length);
			MemoryMarshal.Write(o[8..], p.Bound);
			MemoryMarshal.AsBytes(p.Out.AsSpan()).CopyTo(o[24..]);
			at += 24 + 4 * p.Out.Length;
		}
		return b;
	}

	private static PosePiece[]? ReadPose(string dir, StagePoses.Skin skin)
	{
		try
		{
			byte[] d = File.ReadAllBytes(Path.Combine(dir, "draws.bin")), g = File.ReadAllBytes(Path.Combine(dir, "geo.bin"));
			Dictionary<(float, float, float), int> at = new Dictionary<(float, float, float), int>(skin.VCount);
			for (int v = 0; v < skin.VCount; v++)
			{
				at.TryAdd((skin.Pos[3 * v], skin.Pos[3 * v + 1], skin.Pos[3 * v + 2]), v);
			}
			PosePiece[] r = new PosePiece[BitConverter.ToInt32(d, 0)];
			for (int i = 0; i < r.Length; i++)
			{
				int t = 8 + 1164 * i + 12;
				int n = BitConverter.ToInt32(d, t + 12) & 0x7fffff;
				PosePiece p = r[i] = new PosePiece { P = Take(0), N = Take(5), T = Take(6), J = new ushort[4 * n], W = new float[4 * n], Out = new float[12 * n] };
				Vector4[] Take(int slot)
				{
					if (BitConverter.ToUInt32(d, t + 48 * slot + 4) != 0 || (BitConverter.ToInt32(d, t + 48 * slot + 12) & 0x7fffff) != n)
					{
						throw new InvalidDataException($"piece {i}: data {slot} is not plain");
					}
					return MemoryMarshal.Cast<byte, Vector4>(g.AsSpan(checked((int)(16L * BitConverter.ToUInt32(d, t + 48 * slot))), 16 * n)).ToArray();
				}
				for (int k = 0; k < n; k++)
				{
					Vector4 q = p.P[k];
					if (!at.TryGetValue((q.X, q.Y, q.Z), out int v))
					{
						float best = float.MaxValue;
						for (int s = 0; s < skin.VCount; s++)
						{
							float x = skin.Pos[3 * s] - q.X, y = skin.Pos[3 * s + 1] - q.Y, z = skin.Pos[3 * s + 2] - q.Z, e = x * x + y * y + z * z;
							if (e < best)
							{
								best = e;
								v = s;
							}
						}
						if (best > 0.02f * 0.02f)
						{
							throw new InvalidDataException($"piece {i}: point {k} is not part of the character's skeleton data");
						}
					}
					for (int c = 0; c < 4; c++)
					{
						p.J[4 * k + c] = skin.Joints[4 * v + c];
						p.W[4 * k + c] = skin.Weights[4 * v + c];
					}
				}
			}
			return r;
		}
		catch (Exception ex)
		{
			Log.Warn($"Game view: {Path.GetFileName(dir)} cannot be posed: {ex.Message}");
			return null;
		}
	}

	/// <summary>The piece in frame `frame` of the clip (no clip = at rest): points, normals, tangents one after the other.</summary>
	private static void Bend(PosePiece p, StagePoses.Anim? a, int frame)
	{
		int n = p.P.Length, jc = a?.JointCount ?? 0, f0 = a == null ? 0 : Math.Clamp(frame, 0, a.Frames - 1) * jc * 12;
		float[] m = a?.M ?? Array.Empty<float>(), o = p.Out;
		Span<float> b = stackalloc float[12];
		for (int v = 0; v < n; v++)
		{
			b.Clear();
			float ws = 0;
			for (int k = 0; k < 4; k++)
			{
				float w = p.W[4 * v + k];
				int j = p.J[4 * v + k];
				if (w <= 0)
				{
					continue;
				}
				ws += w;
				if (j >= jc)
				{
					b[0] += w;
					b[5] += w;
					b[10] += w;
					continue;
				}
				for (int c = 0; c < 12; c++)
				{
					b[c] += w * m[f0 + 12 * j + c];
				}
			}
			if (ws <= 1e-6f)
			{
				b[0] = b[5] = b[10] = ws = 1;
			}
			Vector4 q = p.P[v], nn = p.N[v], tt = p.T[v];
			Vector3 x = new Vector3(b[0] * q.X + b[1] * q.Y + b[2] * q.Z + b[3], b[4] * q.X + b[5] * q.Y + b[6] * q.Z + b[7], b[8] * q.X + b[9] * q.Y + b[10] * q.Z + b[11]) / ws;
			Put(4 * v, x, q.W);
			Put(4 * (n + v), Turn(b, nn), nn.W);
			Put(4 * (2 * n + v), Turn(b, tt), tt.W);
		}
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		for (int v = 0; v < n; v++)
		{
			Vector3 q = new Vector3(o[4 * v], o[4 * v + 1], o[4 * v + 2]);
			lo = Vector3.Min(lo, q);
			hi = Vector3.Max(hi, q);
		}
		p.Bound = new Vector4((lo + hi) * 0.5f, (hi - lo).Length() * 0.5f);

		static Vector3 Turn(Span<float> b, Vector4 v)
		{
			Vector3 r = new Vector3(b[0] * v.X + b[1] * v.Y + b[2] * v.Z, b[4] * v.X + b[5] * v.Y + b[6] * v.Z, b[8] * v.X + b[9] * v.Y + b[10] * v.Z);
			float l = r.Length();
			return l > 1e-9f ? r / l : new Vector3(v.X, v.Y, v.Z);
		}

		void Put(int i, Vector3 v, float w)
		{
			o[i] = v.X;
			o[i + 1] = v.Y;
			o[i + 2] = v.Z;
			o[i + 3] = w;
		}
	}
}
