using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// The gun workbench of CUSTOMIZE | WEAPONS: where it stands in each menu scene (tools/features/bench_places.json) and the page's own
/// layout math (customize_weapons.c czw_*): how a gun lies, where the camera is, where the lamps are. Bench frame: x along the bench, y up,
/// z towards the player; yaw 0 = the bench's front faces world +Z.
/// </summary>
public sealed class BenchPlaces
{
	public const float Rad = 0.01745329f;

	/// <summary>The bench model in its own frame and its table height.</summary>
	public static readonly Vector3 BenchMin = new Vector3(0f, 0f, -1.03f), BenchMax = new Vector3(1.9f, 1.02f, 0.03f);

	public sealed class Lamp
	{
		public Vector3 Pos, Aim, Color;
		public float Intensity, Cone;
		public bool Shadow;

		public Lamp Copy() => (Lamp)MemberwiseClone();
	}

	/// <summary>The camera of one gun: degrees, metres; At = what it looks at, from the gun's middle (bench frame).</summary>
	public sealed class View
	{
		public float Pitch, Yaw, Fov, Dist, Side;
		public Vector3 At;
	}

	/// <summary>What one gun has of its own: how far it is moved and turned (bench frame, degrees: y, then x, then z; [0] first side, [1] flipped) and its camera.</summary>
	public sealed class Own
	{
		public readonly Vector3[] Move = new Vector3[2], Turn = new Vector3[2];
		public View? Cam;

		public bool Empty => Cam == null && Move.All(v => v == Vector3.Zero) && Turn.All(v => v == Vector3.Zero);

		public Own Copy()
		{
			Own o = new Own { Cam = Cam == null ? null : new View { Pitch = Cam.Pitch, Yaw = Cam.Yaw, Fov = Cam.Fov, Dist = Cam.Dist, Side = Cam.Side, At = Cam.At } };
			Move.CopyTo(o.Move, 0);
			Turn.CopyTo(o.Turn, 0);
			return o;
		}
	}

	private static Quaternion Euler(Vector3 d) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, d.Y * Rad) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, d.X * Rad) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, d.Z * Rad);

	private static Vector3 Degrees(Quaternion q)
	{
		Vector3 x = Vector3.Transform(Vector3.UnitX, q), y = Vector3.Transform(Vector3.UnitY, q), z = Vector3.Transform(Vector3.UnitZ, q);
		return new Vector3(MathF.Asin(Math.Clamp(-z.Y, -1f, 1f)), MathF.Atan2(z.X, z.Z), MathF.Atan2(x.Y, y.Y)) / Rad;
	}

	public sealed class Place
	{
		/// <summary>weapon/model -> what that gun has of its own.</summary>
		public SortedDictionary<string, Own> Guns = new SortedDictionary<string, Own>(StringComparer.Ordinal);

		public Own? OwnOf(Gun g) => Guns.GetValueOrDefault(g.Id);

		public Own OwnFor(Gun g)
		{
			if (!Guns.TryGetValue(g.Id, out Own? o))
			{
				Guns[g.Id] = o = new Own();
			}
			return o;
		}

		public string Scene = "";
		public Vector3 Pos;
		public float Yaw;
		public string Actor = "";

		/// <summary>The model inside the layout: where its origin is (bench frame) and how it is turned. 0 = the No Return bench's own frame.</summary>
		public Vector3 Offset;
		public float Turn;
		public Vector3 Spot, Long;
		public float Pitch, Fov, Near, Far, Scale, Side;
		public Lamp[] Lamps = { new Lamp(), new Lamp(), new Lamp() };
		public Vector3 Move;
		public float Gain;

		public Place Copy()
		{
			Place p = (Place)MemberwiseClone();
			p.Lamps = Lamps.Select(l => l.Copy()).ToArray();
			p.Guns = new SortedDictionary<string, Own>(Guns.ToDictionary(k => k.Key, k => k.Value.Copy()), StringComparer.Ordinal);
			return p;
		}

		public bool Same(Place o) => string.Join("\n", Lines(this)) == string.Join("\n", Lines(o));

		public Vector3 World(Vector3 p)
		{
			float s = MathF.Sin(Yaw * Rad), c = MathF.Cos(Yaw * Rad);
			return Pos + new Vector3(p.X * c + p.Z * s, p.Y, -p.X * s + p.Z * c);
		}

		public Vector3 Local(Vector3 w)
		{
			float s = MathF.Sin(Yaw * Rad), c = MathF.Cos(Yaw * Rad);
			Vector3 d = w - Pos;
			return new Vector3(d.X * c - d.Z * s, d.Y, d.X * s + d.Z * c);
		}

		public Vector3 ModelPos => World(Offset);

		public Quaternion ModelTurn => Quaternion.CreateFromAxisAngle(Vector3.UnitY, (Yaw + Turn) * Rad);

		/// <summary>Camera distance for a gun and the tan of half its view across.</summary>
		public (float D, float Th) Dist(float len)
		{
			float th = MathF.Tan(Fov * 0.5f * Rad), d = len / (1.2f * th);
			d = MathF.Max(d, Near);
			if (d > Far)
			{
				d = Far;
				th = len / (1.2f * d);
			}
			return (d, th);
		}

		/// <summary>0 = a pistol's distance, 1 = the farthest.</summary>
		public float FarPart(float d) => Math.Clamp((d - Near) / (Far - Near + 0.001f), 0f, 1f);

		public float U(Gun g) => FarPart(Dist(g.Len).D);

		public Vector3 GunMid(float u, float h, float dz) => World(Spot + Long * u + new Vector3(0f, h, dz));

		/// <summary>Place and turn of a gun's model; flip 0 = first side, 1 = the other.</summary>
		public (Vector3 Pos, Quaternion Q) GunPose(Gun g, float flip)
		{
			float u = U(g), t = flip * MathF.PI, c = MathF.Cos(t), s = MathF.Sin(t);
			float y = Yaw * Rad + (112f - 10f * u + (g.Bow ? 90f : flip * (136f + 20f * u))) * Rad;
			Quaternion q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, y) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (g.Bow ? 0f : t) - MathF.PI / 2f);
			if (g.Bow)
			{
				q *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, t);
			}
			float h = (c > 0f ? g.Half * c : -g.Half2 * c) + g.Hy * s + 0.01f * s + 0.15f * u * s;
			float dz = g.Bow ? 0f : 0.32f * g.Len * s;
			Vector3 mid = GunMid(u, h, dz);
			if (OwnOf(g) is Own o)
			{
				Quaternion b = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw * Rad);
				q = b * Euler(Vector3.Lerp(o.Turn[0], o.Turn[1], flip)) * Quaternion.Conjugate(b) * q;
				mid += Vector3.Transform(Vector3.Lerp(o.Move[0], o.Move[1], flip), b);
			}
			return (mid - Vector3.Transform(new Vector3(0f, g.Yc, g.Zc), q), q);
		}

		/// <summary>This gun alone, on this side, gets this place and turn of its model.</summary>
		public void SetGunPose(Gun g, int flip, Vector3 pos, Quaternion q)
		{
			Own o = OwnFor(g);
			o.Move[flip] = o.Turn[flip] = Vector3.Zero;
			Vector3 c = new Vector3(0f, g.Yc, g.Zc);
			(Vector3 p0, Quaternion q0) = GunPose(g, flip);
			Quaternion b = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw * Rad), back = Quaternion.Conjugate(b);
			o.Turn[flip] = Degrees(Quaternion.Normalize(back * q * Quaternion.Conjugate(q0) * b));
			o.Move[flip] = Vector3.Transform(pos + Vector3.Transform(c, q) - p0 - Vector3.Transform(c, q0), back);
		}

		/// <summary>The camera numbers of a gun: its own, else what every gun has.</summary>
		public View ViewOf(Gun g)
		{
			if (OwnOf(g)?.Cam is View v)
			{
				return new View { Pitch = v.Pitch, Yaw = v.Yaw, Fov = v.Fov, Dist = v.Dist, Side = v.Side, At = v.At };
			}
			(float d, float th) = Dist(g.Len);
			return new View { Pitch = Pitch, Fov = 2f * MathF.Atan(th) / Rad, Dist = d * Scale, Side = Side };
		}

		/// <summary>This gun alone gets a camera that stands here and looks there; its picture width stays.</summary>
		public void SetCamera(Gun g, Vector3 pos, Vector3 fwd)
		{
			View v = ViewOf(g);
			fwd = Vector3.Normalize(fwd);
			v.Pitch = Math.Clamp(MathF.Asin(Math.Clamp(-fwd.Y, -1f, 1f)) / Rad, -89f, 89f);
			v.Yaw = MathF.IEEERemainder(MathF.Atan2(-fwd.X, -fwd.Z) / Rad - Yaw, 360f);
			Vector3 mid = GunMid(U(g), 0.02f, 0f);
			v.Dist = MathF.Max(0.15f, Vector3.Dot(mid - pos, fwd));
			v.At = default;
			OwnFor(g).Cam = v;
			Vector3 off = pos - Camera(g, 0f).Pos;
			v.At = Vector3.Transform(off, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -Yaw * Rad));
		}

		/// <summary>The page's camera for a gun: place, direction, field of view across (degrees). zoom 0..1.</summary>
		public (Vector3 Pos, Vector3 Fwd, float Fov) Camera(Gun g, float zoom)
		{
			(float d, float th) = Dist(g.Len);
			Vector3 mid = GunMid(FarPart(d), 0.02f, 0f);
			d *= Scale;
			float p = Pitch * Rad, y = Yaw * Rad, sd = Side;
			if (OwnOf(g)?.Cam is View v)
			{
				(d, th, p, sd) = (v.Dist, MathF.Tan(v.Fov * 0.5f * Rad), v.Pitch * Rad, v.Side);
				mid += World(v.At) - Pos;
				y += v.Yaw * Rad;
			}
			d *= MathF.Pow(1f - 0.38f, zoom);
			float side = sd * th * d;
			Vector3 pos = mid + new Vector3(MathF.Sin(y) * d * MathF.Cos(p) - MathF.Cos(y) * side, d * MathF.Sin(p), MathF.Cos(y) * d * MathF.Cos(p) + MathF.Sin(y) * side);
			Vector3 fwd = new Vector3(-MathF.Sin(y) * MathF.Cos(p), -MathF.Sin(p), -MathF.Cos(y) * MathF.Cos(p));
			return (pos, fwd, 2f * MathF.Atan(th) / Rad);
		}

		/// <summary>A lamp as the page sets it for a gun.</summary>
		public (Vector3 Pos, Vector3 Aim, float Intensity) LampFor(int i, float u) => (World(Lamps[i].Pos + Move * u), World(Lamps[i].Aim + Move * u), Lamps[i].Intensity * (1f + (Gain - 1f) * u));
	}

	public sealed class Gun
	{
		public string Weapon = "", WeaponName = "", Key = "", Label = "", Art = "", Inner = "", Card = "", Pak = "";
		public float Yc, Zc, Len, Half, Half2, Hy;
		public int Flags;

		/// <summary>The gun's name in the file.</summary>
		public string Id => Weapon + "/" + Key;

		public bool Bow => (Flags & 2) != 0;

		public override string ToString() => WeaponName + " - " + Label;
	}

	// ------------------------------------------------------------------ the gun list (bench-guns/guns.json, made by sdk/bench_guns.py)

	public const string BenchArt = "wb-bench";

	public static List<Gun> LoadGuns(string dir)
	{
		List<Gun> r = new List<Gun>();
		string f = Path.Combine(dir, "guns.json");
		if (!File.Exists(f))
		{
			return r;
		}
		JObject o = JObject.Parse(File.ReadAllText(f));
		LookDictionaries.LocalArt[BenchArt] = (Path.Combine(dir, BenchArt + ".pak"), (string?)o["benchArt"] ?? "t2r-hub-workbench");
		foreach (JToken g in (JArray)o["guns"]!)
		{
			foreach (JToken m in (JArray)g["models"]!)
			{
				Gun x = new Gun
				{
					Weapon = (string)g["weapon"]!, WeaponName = (string)g["name"]!, Key = (string)m["key"]!, Label = (string)m["label"]!, Art = (string)m["art"]!, Inner = (string)m["inner"]!,
					Card = (string?)m["card"] ?? "", Yc = (float)m["yc"]!, Zc = (float)m["zc"]!, Len = (float)m["len"]!, Half = (float)m["half"]!, Half2 = (float)m["half2"]!, Hy = (float)m["hy"]!, Flags = (int)m["flags"]!
				};
				x.Pak = Path.Combine(dir, x.Art + ".pak");
				if (File.Exists(x.Pak))
				{
					LookDictionaries.LocalArt[x.Art] = (x.Pak, x.Inner);
					r.Add(x);
				}
			}
		}
		return r;
	}

	// ------------------------------------------------------------------ the bench models (bench-guns/benches.json)

	public sealed class Model
	{
		/// <summary>Actor = the name the game spawns ("" = none). Art = the name the editor draws.</summary>
		public string Actor = "", Art = "", Label = "", Where = "", Level = "";

		public override string ToString() => Label;
	}

	public static List<Model> LoadModels(string dir)
	{
		List<Model> r = new List<Model>();
		string f = Path.Combine(dir, "benches.json");
		if (!File.Exists(f))
		{
			return r;
		}
		foreach (JToken m in JArray.Parse(File.ReadAllText(f)))
		{
			Model x = new Model { Actor = (string)m["actor"]!, Art = (string)m["art"]!, Label = (string)m["label"]!, Where = (string?)m["where"] ?? "", Level = (string?)m["level"] ?? "" };
			if ((string?)m["pak"] is string pak)
			{
				string full = Path.Combine(dir, pak);
				if (!File.Exists(full))
				{
					continue;
				}
				LookDictionaries.LocalArt[x.Art] = (full, (string?)m["inner"] ?? x.Art);
			}
			r.Add(x);
		}
		return r;
	}

	/// <summary>Where a bench model has its table, measured on its triangles (model's own frame).</summary>
	public sealed class Fit
	{
		public float Top, Floor;
		public Vector2 Size;   // of the table top (along, deep)
		public Vector2 Spot;   // the free place for a gun, in the turned frame
		public float Turn;     // degrees: the front then faces +z
		public float Covered;  // part of a long gun's place that something stands on
		public bool Found;
	}

	/// <summary>Where a gun lies best on a bench model: every table height, every side as the front and every spot is tried. A spot is good where the table is
	/// flat under the whole gun, nothing stands on it and the player's camera (68.5 degrees down, from the front) sees it.</summary>
	public static Fit Measure(BenchCheck.Mesh m)
	{
		Fit f = new Fit();
		int tris = m.I.Length / 3;
		if (tris == 0)
		{
			return f;
		}
		f.Floor = m.I.Min(i => m.V[i].Y);
		float[] area = new float[80], edges = new float[90];
		List<Vector3> soup = new List<Vector3>(m.I.Length);
		for (int i = 0; i < tris; i++)
		{
			Vector3 a = m.V[m.I[3 * i]], b = m.V[m.I[3 * i + 1]], c = m.V[m.I[3 * i + 2]], n = Vector3.Cross(b - a, c - a);
			soup.Add(a);
			soup.Add(b);
			soup.Add(c);
			float l = n.Length(), y = (a.Y + b.Y + c.Y) / 3f - f.Floor;
			if (l > 1e-9f && MathF.Abs(n.Y) / l > 0.97f && y is > 0.5f and < 1.4f)
			{
				area[(int)(y / 0.02f)] += l * 0.5f;
			}
			foreach ((Vector3 p, Vector3 q) in new[] { (a, b), (b, c), (c, a) })
			{
				Vector3 d = q - p;
				float h = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
				if (h > 0.15f && MathF.Abs(d.Y) < 0.05f * h)
				{
					edges[(int)((MathF.Atan2(d.Z, d.X) / Rad + 360.5f) % 90f)] += h * h;
				}
			}
		}
		float dir = Enumerable.Range(0, 90).OrderByDescending(k => edges[k] + 0.6f * (edges[(k + 1) % 90] + edges[(k + 89) % 90])).First();
		TriBvh rays = new TriBvh(soup, Enumerable.Repeat(0, tris).ToList());
		Vector2 Rot(Vector2 v, float deg)
		{
			float s = MathF.Sin(deg * Rad), c = MathF.Cos(deg * Rad);
			return new Vector2(v.X * c + v.Y * s, -v.X * s + v.Y * c);
		}
		List<int> heights = Enumerable.Range(1, 78).Where(k => area[k] >= area[k - 1] && area[k] > area[k + 1] && area[k] + area[k - 1] + area[k + 1] > 0.12f).OrderByDescending(k => area[k] + area[k - 1] + area[k + 1]).Take(5).ToList();
		const float Cell = 0.04f, GunX = 1.08f, GunZ = 0.44f;
		int wx = (int)(GunX / Cell), wz = (int)(GunZ / Cell);
		float bestCost = float.MaxValue;
		foreach (int k in heights)
		{
			float top = f.Floor + (k + 0.5f) * 0.02f;
			for (int side = 0; side < 4; side++)
			{
				float ang = dir + 90f * side;
				Vector2 lo = new Vector2(float.MaxValue), hi = new Vector2(float.MinValue);
				for (int i = 0; i < soup.Count; i++)
				{
					if (MathF.Abs(soup[i].Y - top) < 0.03f)
					{
						Vector2 r = Rot(new Vector2(soup[i].X, soup[i].Z), ang);
						lo = Vector2.Min(lo, r);
						hi = Vector2.Max(hi, r);
					}
				}
				int nx = (int)((hi.X - lo.X) / Cell), nz = (int)((hi.Y - lo.Y) / Cell);
				if (nx < 8 || nz < 5 || nx > 200 || nz > 200)
				{
					continue;
				}
				(int nx0, int nz0) = (nx, nz);
				nx = Math.Max(nx, wx);
				nz = Math.Max(nz, wz);
				lo -= new Vector2(nx - nx0, nz - nz0) * (Cell * 0.5f);   // a small table: the gun lies over its middle
				Vector2 back = Rot(new Vector2(0f, 0.3665f), -ang);
				Vector3 toCam = new Vector3(back.X, 0.9304f, back.Y);
				float[] bad = new float[(nx + 1) * (nz + 1)], at = new float[nx * nz];
				for (int z = 0; z < nz; z++)
				{
					float row = 0f;
					for (int x = 0; x < nx; x++)
					{
						Vector2 w = Rot(lo + new Vector2((x + 0.5f) * Cell, (z + 0.5f) * Cell), -ang);
						float t = rays.Ray(new Vector3(w.X, top + 0.2f, w.Y), -Vector3.UnitY, 0.3f).T;
						float y = t >= 0f && t < 0.3f ? top + 0.2f - t : float.MinValue;
						at[z * nx + x] = y;
						float b = y == float.MinValue ? 1f : MathF.Min(1f, MathF.Max(0f, MathF.Abs(y - top) - 0.011f) * 50f);
						float s = rays.Ray(new Vector3(w.X, top + 0.07f, w.Y), toCam, 1.6f).T;
						row += b + (s >= 0f && s < 1.6f ? 0.8f : 0f);
						bad[(z + 1) * (nx + 1) + x + 1] = bad[z * (nx + 1) + x + 1] + row;
					}
				}
				for (int z = 0; z + wz <= nz; z++)
				{
					for (int x = 0; x + wx <= nx; x++)
					{
						float sum = bad[(z + wz) * (nx + 1) + x + wx] - bad[z * (nx + 1) + x + wx] - bad[(z + wz) * (nx + 1) + x] + bad[z * (nx + 1) + x], part = sum / (wx * wz);
						float cx = (x + wx * 0.5f) / nx, cz = (z + wz * 0.5f) / nz;
						float cost = part + 0.04f * MathF.Abs(cx - 0.5f) + 0.08f * MathF.Abs(cz - 0.6f) + (k * 0.02f is > 0.75f and < 1.15f ? 0f : 0.12f) + (hi.X - lo.X < hi.Y - lo.Y ? 0.08f : 0f);
						if (cost < bestCost)
						{
							bestCost = cost;
							f.Found = true;
							f.Covered = part;
							f.Spot = lo + new Vector2((x + wx * 0.5f) * Cell, (z + wz * 0.5f) * Cell);
							f.Size = hi - lo;
							f.Turn = ang > 180f ? ang - 360f : ang;
							List<float> ys = new List<float>();
							for (int j = z; j < z + wz; j++)
							{
								for (int i = x; i < x + wx; i++)
								{
									if (MathF.Abs(at[j * nx + i] - top) < 0.03f)
									{
										ys.Add(at[j * nx + i]);
									}
								}
							}
							ys.Sort();
							f.Top = ys.Count > 0 ? ys[ys.Count * 3 / 4] : top;
						}
					}
				}
			}
		}
		return f;
	}

	/// <summary>Another bench model: it is turned and set so that its free place lies under the gun; gun, lamps and camera only go up or down to its table top.</summary>
	public static void Use(Place p, Model m, Fit f)
	{
		p.Actor = m.Actor;
		float up = 1.02f - p.Spot.Y;
		if (m.Art == BenchArt || !f.Found)
		{
			p.Offset = default;
			p.Turn = 0f;
		}
		else
		{
			Vector3 gun = p.Spot + p.Long;
			p.Turn = f.Turn;
			p.Offset = new Vector3(gun.X - f.Spot.X, -f.Floor, gun.Z - f.Spot.Y);
			up = f.Top - f.Floor - p.Spot.Y;
		}
		Vector3 d = new Vector3(0f, up, 0f);
		p.Spot += d;
		foreach (Lamp l in p.Lamps)
		{
			l.Pos += d;
			l.Aim += d;
		}
	}

	// ------------------------------------------------------------------ the file

	public string Path_ = "";
	public JObject Doc = new JObject();
	public readonly Dictionary<string, Place> Scenes = new Dictionary<string, Place>();

	public static readonly string[] SceneNames = { "wlf", "ser" };

	private static Vector3 V3(JToken? t) => t is JArray a && a.Count == 3 ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : throw new InvalidDataException("three numbers expected");

	public static BenchPlaces Load(string path)
	{
		BenchPlaces b = new BenchPlaces { Path_ = path, Doc = JObject.Parse(File.ReadAllText(path)) };
		if ((int?)b.Doc["format"] != 1)
		{
			throw new InvalidDataException("bench places: format 1 expected");
		}
		foreach (JProperty p in ((JObject)b.Doc["scenes"]!).Properties())
		{
			JToken s = p.Value, be = s["bench"]!, g = s["gun"]!, c = s["camera"]!, l = s["lamps_long"]!;
			Place q = new Place
			{
				Scene = p.Name, Pos = V3(be["pos"]), Yaw = (float)be["yaw"]!, Actor = (string?)be["actor"] ?? "", Turn = (float?)be["turn"] ?? 0f, Offset = be["offset"] != null ? V3(be["offset"]) : default, Spot = V3(g["spot"]), Long = V3(g["long"]),
				Pitch = (float)c["pitch"]!, Fov = (float)c["fov"]!, Near = (float)c["near"]!, Far = (float)c["far"]!, Scale = (float)c["scale"]!, Side = (float)c["side"]!, Move = V3(l["move"]), Gain = (float)l["gain"]!
			};
			foreach (JToken o in s["guns"] as JArray ?? new JArray())
			{
				Own w = q.Guns[(string)o["gun"]!] = new Own();
				w.Move[0] = o["move"] != null ? V3(o["move"]) : default;
				w.Turn[0] = o["turn"] != null ? V3(o["turn"]) : default;
				w.Move[1] = o["move2"] != null ? V3(o["move2"]) : default;
				w.Turn[1] = o["turn2"] != null ? V3(o["turn2"]) : default;
				if (o["camera"] is JToken cm)
				{
					w.Cam = new View { Pitch = (float)cm["pitch"]!, Yaw = (float)cm["yaw"]!, Fov = (float)cm["fov"]!, Dist = (float)cm["dist"]!, Side = (float)cm["side"]!, At = V3(cm["at"]) };
				}
			}
			JArray la = (JArray)s["lamps"]!;
			for (int i = 0; i < 3; i++)
			{
				q.Lamps[i] = new Lamp { Pos = V3(la[i]["pos"]), Aim = V3(la[i]["aim"]), Color = V3(la[i]["color"]), Intensity = (float)la[i]["intensity"]!, Cone = (float)la[i]["cone"]!, Shadow = (float)la[i]["shadow"]! > 0.5f };
			}
			b.Scenes[p.Name] = q;
		}
		return b;
	}

	private static string N(float v)
	{
		string s = MathF.Round(v, 3).ToString("0.0##", CultureInfo.InvariantCulture);
		return s == "-0.0" ? "0.0" : s;
	}

	private static JArray A(Vector3 v) => new JArray(v.X, v.Y, v.Z);

	private void Put(Place p)
	{
		JToken s = Doc["scenes"]![p.Scene]!;
		s["bench"]!["pos"] = A(p.Pos);
		s["bench"]!["yaw"] = p.Yaw;
		s["bench"]!["actor"] = p.Actor;
		if (p.Turn != 0f || p.Offset != Vector3.Zero || s["bench"]!["turn"] != null)   // (a file that never had them keeps its keys)
		{
			s["bench"]!["offset"] = A(p.Offset);
			s["bench"]!["turn"] = p.Turn;
		}
		s["gun"]!["spot"] = A(p.Spot);
		s["gun"]!["long"] = A(p.Long);
		JToken c = s["camera"]!;
		(c["pitch"], c["fov"], c["near"], c["far"], c["scale"], c["side"]) = (p.Pitch, p.Fov, p.Near, p.Far, p.Scale, p.Side);
		for (int i = 0; i < 3; i++)
		{
			JToken l = s["lamps"]![i]!;
			(l["pos"], l["aim"], l["color"], l["intensity"], l["cone"], l["shadow"]) = (A(p.Lamps[i].Pos), A(p.Lamps[i].Aim), A(p.Lamps[i].Color), p.Lamps[i].Intensity, p.Lamps[i].Cone, p.Lamps[i].Shadow ? 1 : 0);
		}
		s["lamps_long"]!["move"] = A(p.Move);
		s["lamps_long"]!["gain"] = p.Gain;
		JArray own = new JArray();
		foreach ((string id, Own o) in p.Guns.Where(x => !x.Value.Empty))
		{
			JObject j = new JObject { ["gun"] = id };
			foreach (var (name, v) in new[] { ("move", o.Move[0]), ("turn", o.Turn[0]), ("move2", o.Move[1]), ("turn2", o.Turn[1]) })
			{
				if (v != Vector3.Zero)
				{
					j[name] = A(v);
				}
			}
			if (o.Cam != null)
			{
				j["camera"] = new JObject { ["pitch"] = o.Cam.Pitch, ["yaw"] = o.Cam.Yaw, ["fov"] = o.Cam.Fov, ["dist"] = o.Cam.Dist, ["side"] = o.Cam.Side, ["at"] = A(o.Cam.At) };
			}
			own.Add(j);
		}
		if (own.Count > 0)
		{
			s["guns"] = own;
		}
		else
		{
			((JObject)s).Remove("guns");
		}
	}

	private static string Inline(JToken t) => t switch
	{
		JObject o => "{" + string.Join(", ", o.Properties().Select(p => Quote(p.Name) + ": " + Inline(p.Value))) + "}",
		JArray a => "[" + string.Join(", ", a.Select(Inline)) + "]",
		JValue { Type: JTokenType.Float } v => N((float)v),
		JValue { Type: JTokenType.String } v => Quote((string)v!),
		_ => t.ToString(Newtonsoft.Json.Formatting.None)
	};

	private static string Quote(string s) => Newtonsoft.Json.JsonConvert.ToString(s);

	/// <summary>The text of the file: the same layout as the hand-written one (one line per group, one per lamp); every key is kept.</summary>
	public string Text()
	{
		foreach (Place p in Scenes.Values)
		{
			Put(p);
		}
		StringBuilder b = new StringBuilder("{\n");
		List<string> top = new List<string>();
		foreach (JProperty p in Doc.Properties())
		{
			if (p.Name != "scenes")
			{
				top.Add("  " + Quote(p.Name) + ": " + Inline(p.Value));
				continue;
			}
			IEnumerable<string> sc = ((JObject)p.Value).Properties().Select(s => "    " + Quote(s.Name) + ": {\n" + string.Join(",\n", ((JObject)s.Value).Properties().Select(k =>
				"      " + Quote(k.Name) + ": " + (k.Value is JArray a && a.Count > 0 && a[0] is JObject ? "[\n" + string.Join(",\n", a.Select(x => "        " + Inline(x))) + "\n      ]" : Inline(k.Value)))) + "\n    }");
			top.Add("  " + Quote(p.Name) + ": {\n" + string.Join(",\n", sc) + "\n  }");
		}
		return b.Append(string.Join(",\n", top)).Append("\n}\n").ToString();
	}

	/// <summary>Writes the file (the old one is kept beside it as .bak). Returns the path.</summary>
	public string Save(string? path = null)
	{
		path ??= Path_;
		string t = Text(), tmp = path + ".saving";
		JObject.Parse(t);
		File.WriteAllText(tmp, t, new UTF8Encoding(false));
		if (File.Exists(path))
		{
			File.Copy(path, path + ".bak", overwrite: true);
		}
		File.Move(tmp, path, overwrite: true);
		return path;
	}

	/// <summary>The lines of t2r-bench-places.txt (next to the exe of a test build: read again every 2 seconds) - as bench_places.py --lines.</summary>
	public static List<string> Lines(Place p)
	{
		int sc = p.Scene == "ser" ? 2 : 1;
		string F(params float[] v) => string.Join(" ", v.Select(x => x.ToString("0.000", CultureInfo.InvariantCulture)));
		List<string> o = new List<string>
		{
			$"bench {sc} {F(p.Pos.X, p.Pos.Y, p.Pos.Z, p.Yaw)} {(p.Actor.Length > 0 ? p.Actor : "-")}" + (p.Turn != 0f || p.Offset != Vector3.Zero ? " " + F(p.Offset.X, p.Offset.Y, p.Offset.Z, p.Turn) : ""),
			$"gun {sc} {F(p.Spot.X, p.Spot.Y, p.Spot.Z, p.Long.X, p.Long.Y, p.Long.Z)}",
			$"cam {sc} {F(p.Pitch, p.Fov, p.Near, p.Far, p.Scale, p.Side)}"
		};
		for (int i = 0; i < 3; i++)
		{
			Lamp l = p.Lamps[i];
			o.Add($"lamp {sc} {i} {F(l.Pos.X, l.Pos.Y, l.Pos.Z, l.Aim.X, l.Aim.Y, l.Aim.Z, l.Color.X, l.Color.Y, l.Color.Z, l.Intensity, l.Cone, l.Shadow ? 1f : 0f)}");
		}
		o.Add($"long {sc} {F(p.Move.X, p.Move.Y, p.Move.Z, p.Gain)}");
		foreach ((string id, Own w) in p.Guns.Where(x => !x.Value.Empty))
		{
			if (w.Move.Concat(w.Turn).Any(v => v != Vector3.Zero))
			{
				o.Add($"gpos {sc} {id} {F(w.Move[0].X, w.Move[0].Y, w.Move[0].Z, w.Turn[0].X, w.Turn[0].Y, w.Turn[0].Z, w.Move[1].X, w.Move[1].Y, w.Move[1].Z, w.Turn[1].X, w.Turn[1].Y, w.Turn[1].Z)}");
			}
			if (w.Cam != null)
			{
				o.Add($"gcam {sc} {id} {F(w.Cam.Pitch, w.Cam.Yaw, w.Cam.Fov, w.Cam.Dist, w.Cam.Side, w.Cam.At.X, w.Cam.At.Y, w.Cam.At.Z)}");
			}
		}
		return o;
	}

	/// <summary>A photo-mode lamp (the kind the page uses) as the Game view's light program takes it: 32 numbers, layout of sdk/gameview/lamps.py.
	/// From the game's set-up code: reach 25 m, linear falloff that ends there, inner cone = 0.7 of the outer one.</summary>
	public static float[] GameLamp(Vector3 pos, Vector3 aim, Vector3 color, float intensity, float coneDeg, bool shadow)
	{
		float[] f = new float[32];
		Vector3 d = aim - pos;
		d = d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : -Vector3.UnitY;
		const float R = 25f;
		float q = 1f / (1f + R), co = MathF.Cos(coneDeg * 0.5f * Rad), ci = MathF.Cos(coneDeg * 0.35f * Rad), den = MathF.Max(ci - co, 1e-5f);
		(f[0], f[1], f[2], f[3]) = (pos.X, pos.Y, pos.Z, R);
		(f[4], f[5], f[6], f[7]) = (color.X * intensity, color.Y * intensity, color.Z * intensity, 3f);
		(f[8], f[9], f[10], f[11]) = (d.X, d.Y, d.Z, 2f);
		(f[12], f[13], f[14], f[15]) = (1f, 0f, 1f / (1f - q), -q / (1f - q));
		(f[16], f[17], f[18], f[19]) = (0f, -co / den, -1f / den, 0f);
		(f[20], f[21], f[22], f[23]) = (0f, 0.02f, 0f, 1f);
		f[24] = shadow ? 0f : -1f;
		f[25] = 1f / MathF.Tan(MathF.Min(MathF.Max(coneDeg, 2f) * 1.02f * Rad, 2.9f) * 0.5f);
		Vector3 r = new Vector3(d.Z, 0f, -d.X);
		r = r.Length() > 1e-4f ? Vector3.Normalize(r) : Vector3.UnitX;
		Vector3 u3 = Vector3.Cross(d, r);
		(f[26], f[27], f[28]) = (r.X, r.Y, r.Z);
		(f[29], f[30], f[31]) = (u3.X, u3.Y, u3.Z);
		return f;
	}
}
