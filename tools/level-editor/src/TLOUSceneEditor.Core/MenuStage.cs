using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// CUSTOMIZE stage kit (
/// the lighting too with a visualizer cone and then a camera + camera preview with the UI"). Pure logic, unit-checked by --selftest-stage.
/// A stage scene is maps-edit/menu-&lt;wlf|ser&gt;/menu-&lt;wlf|ser&gt;.pak (tools/maps/editor_menu_stage.py prepare) with the markers
/// cz-model-0 / cz-model-1          front / back stand place (feet), facing = the marker's +Z (yaw = atan2(fx, fz))
/// cz-camera                        the stage camera, +Z = the view (yaw + pitch DOWN-positive, roll ignored)
/// cz-light-&lt;i&gt; / cz-light-&lt;i&gt;-aim  photo-mode spot light i (0 key, 1 rim, 2 back-model key) and the point it is aimed at
/// and the sidecar menu-&lt;key&gt;.stage.json (camera fov, per light rgb / intensity / cone / shadow) that the pak cannot hold.
/// The game side reads the lines of Lines (tools/ext/customize_stage.c "Scene Editor layout").
/// </summary>
public static class MenuStage
{
	public const string Model0 = "cz-model-0";
	public const string Model1 = "cz-model-1";
	public const string CameraName = "cz-camera";

	public static string LightName(int i) => $"cz-light-{i}";

	public static string AimName(int i) => $"cz-light-{i}-aim";

	public static readonly string[] AllNames = { Model0, Model1, CameraName, LightName(0), AimName(0), LightName(1), AimName(1), LightName(2), AimName(2) };

	public static bool IsStageKey(string? key) => key != null && key.StartsWith("menu-", StringComparison.OrdinalIgnoreCase);

	public static bool IsStageMarker(Spawner? s) => s != null && (s.SpawnerName ?? "").StartsWith("cz-", StringComparison.Ordinal);

	/// <summary>menu-wlf -> 1, menu-ser -> 2 (customize_stage.c scene numbers), else 0.</summary>
	public static int SceneOf(string? key) => string.Equals(key, "menu-wlf", StringComparison.OrdinalIgnoreCase) ? 1 : string.Equals(key, "menu-ser", StringComparison.OrdinalIgnoreCase) ? 2 : 0;

	/// <summary>Light index of cz-light-i / cz-light-i-aim, else -1.</summary>
	public static int LightIndex(Spawner? s, out bool aim)
	{
		aim = false;
		string n = s?.SpawnerName ?? "";
		if (!n.StartsWith("cz-light-", StringComparison.Ordinal) || n.Length < 10 || !char.IsDigit(n[9]))
		{
			return -1;
		}
		aim = n.EndsWith("-aim", StringComparison.Ordinal);
		return n[9] - '0';
	}

	// ------------------------------------------------------------------ the characters (bind pose, feet at the origin, facing +Z)

	public const string LookWlf = "t2r-stage-wlf-male";
	public const string LookSer = "t2r-stage-ser-male";

	/// <summary>Front = the edited faction's body: WLF militia-male-11 kit + d legs; Seraphite scar-male-a jacket kit + a legs + hood up.</summary>
	public static readonly Dictionary<string, string[]> Looks = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
	{
		[LookWlf] = new[] { "militia-male-head-11", "militia-male-11-torso", "militia-male-11-torso-uparm-l", "militia-male-11-torso-loarm-l", "militia-male-11-torso-uparm-r",
			"militia-male-11-torso-loarm-r", "militia-male-d-holster", "militia-male-d-legs", "militia-male-d-legs-upleg-l", "militia-male-d-legs-loleg-l", "militia-male-d-legs-upleg-r",
			"militia-male-d-legs-loleg-r" },
		[LookSer] = new[] { "scar-male-head-11", "scar-male-hoodup", "scar-male-a-jacket-torso", "scar-male-a-jacket-torso-uparm-l", "scar-male-a-jacket-torso-loarm-l",
			"scar-male-a-jacket-torso-uparm-r", "scar-male-a-jacket-torso-loarm-r", "scar-male-a-jacket-cloth", "scar-male-a-legs", "scar-male-a-legs-upleg-l", "scar-male-a-legs-loleg-l",
			"scar-male-a-legs-upleg-r", "scar-male-a-legs-loleg-r" }
	};

	public static void RegisterLooks()
	{
		foreach (var (name, parts) in Looks)
		{
			LookDictionaries.RegisterLook(name, parts);
		}
	}

	/// <summary>t2r-stage-&lt;wlf|ser&gt;-&lt;male|female&gt;: the stage look of a faction (fac 0 WLF, 1 Seraphites) and body (sex 0 male, 1 female).</summary>
	public static string LookName(int fac, int sex) => $"t2r-stage-{(fac == 1 ? "ser" : "wlf")}-{(sex == 1 ? "female" : "male")}";

	/// <summary>A stage look name -> (fac, sex); false for any other art group.</summary>
	public static bool ParseLook(string? art, out int fac, out int sex)
	{
		fac = sex = 0;
		string a = (art ?? "").ToLowerInvariant();
		if (!a.StartsWith("t2r-stage-", StringComparison.Ordinal))
		{
			return false;
		}
		string[] p = a.Substring(10).Split('-');
		if (p.Length != 2 || (p[0] != "wlf" && p[0] != "ser") || (p[1] != "male" && p[1] != "female"))
		{
			return false;
		}
		fac = p[0] == "ser" ? 1 : 0;
		sex = p[1] == "female" ? 1 : 0;
		return true;
	}

	/// <summary>The faction of a stage model when its art is not a stage look: front = the scene's faction, back = the other one.</summary>
	public static int DefaultFac(int scene, int slot) => (scene == 2) == (slot == 0) ? 1 : 0;

	public const float BodyHeight = 1.75f;

	// ------------------------------------------------------------------ parameters (the sidecar)

	public sealed class LightParams
	{
		public float R = 1f, G = 1f, B = 1f, Intensity = 5f, Cone = 40f;
		public bool Shadow;

		public int Rgb24 => (Byte(R) << 16) | (Byte(G) << 8) | Byte(B);

		private static int Byte(float v) => Math.Clamp((int)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f), 0, 255);
	}

	/// <summary>Per stage model (0 front, 1 back): the body shown (fac 0 WLF / 1 Seraphites, sex 0 male / 1 female) and the pose clip ("" = none).</summary>
	public sealed class ModelParams
	{
		public int Fac, Sex;
		public string Clip = "";
		public float Frame;
		public float Speed = 1f;
		public bool Playing = true;
	}

	public sealed class Params
	{
		public string Key = "";
		public int Scene;
		public string Front = "", Back = "";
		public string Repo = "";
		public float Fov = 40f;
		public LightParams[] Lights = { new LightParams(), new LightParams(), new LightParams() };
		public ModelParams[] Models = { new ModelParams(), new ModelParams() };
		/// <summary>The whole json as read: unknown fields survive a save.</summary>
		public JObject Raw = new JObject();
	}

	/// <summary>maps-edit/menu-wlf/menu-wlf.pak -> maps-edit/menu-wlf/menu-wlf.stage.json</summary>
	public static string SidecarPath(string pakPath) => Path.Combine(Path.GetDirectoryName(pakPath) ?? "", Path.GetFileNameWithoutExtension(pakPath).Replace(".baseline", "") + ".stage.json");

	/// <summary>Defaults of customize_stage.c (CZS.lt / CZS.fov) for a scene without a sidecar.</summary>
	public static Params Defaults(string key)
	{
		int sc = SceneOf(key);
		Params p = new Params { Key = key, Scene = sc, Front = sc == 2 ? "ser" : "wlf", Back = sc == 2 ? "wlf" : "ser" };
		float[][] lt = { new[] { 1.00f, 0.90f, 0.78f, 6.0f, 40.0f, 1f }, new[] { 0.70f, 0.82f, 1.00f, 8.0f, 35.0f, 0f }, new[] { 1.00f, 0.92f, 0.82f, 3.0f, 30.0f, 0f } };
		for (int i = 0; i < 3; i++)
		{
			p.Lights[i] = new LightParams { R = lt[i][0], G = lt[i][1], B = lt[i][2], Intensity = lt[i][3], Cone = lt[i][4], Shadow = lt[i][5] > 0.5f };
		}
		for (int k = 0; k < 2; k++)
		{
			p.Models[k] = new ModelParams { Fac = DefaultFac(sc, k) };
		}
		return p;
	}

	public static Params Load(string path, string key)
	{
		Params p = Defaults(key);
		if (!File.Exists(path))
		{
			return p;
		}
		JObject o = JObject.Parse(File.ReadAllText(path));
		p.Raw = o;
		p.Scene = (int?)o["scene"] ?? p.Scene;
		p.Front = (string?)o["front"] ?? p.Front;
		p.Back = (string?)o["back"] ?? p.Back;
		p.Repo = (string?)o["repo"] ?? "";
		p.Fov = (float?)o["camera"]?["fov"] ?? p.Fov;
		if (o["lights"] is JArray la)
		{
			for (int i = 0; i < 3 && i < la.Count; i++)
			{
				JToken l = la[i];
				LightParams lp = p.Lights[i];
				if (l["rgb"] is JArray c && c.Count == 3)
				{
					lp.R = (float)c[0];
					lp.G = (float)c[1];
					lp.B = (float)c[2];
				}
				lp.Intensity = (float?)l["intensity"] ?? lp.Intensity;
				lp.Cone = (float?)l["cone"] ?? lp.Cone;
				lp.Shadow = ((int?)l["shadow"] ?? (lp.Shadow ? 1 : 0)) != 0;
			}
		}
		if (o["models"] is JArray ma)
		{
			for (int k = 0; k < 2 && k < ma.Count; k++)
			{
				JToken m = ma[k];
				ModelParams mp = p.Models[k];
				mp.Fac = (int?)m["fac"] ?? mp.Fac;
				mp.Sex = (int?)m["sex"] ?? mp.Sex;
				mp.Clip = (string?)m["clip"] ?? "";
				mp.Frame = (float?)m["frame"] ?? 0f;
				mp.Speed = (float?)m["speed"] ?? 1f;
			}
		}
		return p;
	}

	/// <summary>Writes the sidecar (temp + move); the fields the editor does not own are kept.</summary>
	public static void Save(Params p, string path)
	{
		JObject o = (JObject)p.Raw.DeepClone();
		o["key"] = p.Key;
		o["scene"] = p.Scene;
		o["front"] = p.Front;
		o["back"] = p.Back;
		if (p.Repo.Length > 0)
		{
			o["repo"] = p.Repo;
		}
		o["camera"] = new JObject { ["fov"] = Math.Round(p.Fov, 3) };
		JArray la = new JArray();
		foreach (LightParams l in p.Lights)
		{
			la.Add(new JObject { ["rgb"] = new JArray(Math.Round(l.R, 4), Math.Round(l.G, 4), Math.Round(l.B, 4)), ["intensity"] = Math.Round(l.Intensity, 4), ["cone"] = Math.Round(l.Cone, 3), ["shadow"] = l.Shadow ? 1 : 0 });
		}
		o["lights"] = la;
		JArray ma = new JArray();
		for (int k = 0; k < 2; k++)
		{
			ModelParams m = p.Models[k];
			ma.Add(new JObject { ["slot"] = k, ["fac"] = m.Fac, ["sex"] = m.Sex, ["clip"] = m.Clip, ["frame"] = Math.Round(m.Frame, 2), ["speed"] = Math.Round(m.Speed, 3) });
		}
		o["models"] = ma;
		o["saved_by"] = "TLOUSceneEditor stage kit " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
		string tmp = path + ".saving";
		File.WriteAllText(tmp, o.ToString(Formatting.Indented));
		File.Move(tmp, path, overwrite: true);
		p.Raw = o;
	}

	// ------------------------------------------------------------------ angles

	public static Vector3 Forward(Quaternion q) => Vector3.Transform(Vector3.UnitZ, q);

	/// <summary>(yaw, pitch) in degrees of the marker's +Z: yaw = atan2(fx, fz), pitch DOWN-positive (the menu camera convention).</summary>
	public static (float Yaw, float Pitch) YawPitch(Quaternion q)
	{
		Vector3 f = Forward(q);
		return (MathF.Atan2(f.X, f.Z) * 180f / MathF.PI, MathF.Atan2(-f.Y, MathF.Sqrt(f.X * f.X + f.Z * f.Z)) * 180f / MathF.PI);
	}

	/// <summary>Yaw about +Y, then pitch about the local +X (positive = looking down): tools/features/menu_scenes.py look_quat.</summary>
	public static Quaternion FromYawPitch(float yawDeg, float pitchDeg)
	{
		float y = yawDeg * MathF.PI / 180f, p = pitchDeg * MathF.PI / 180f;
		return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, y) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, p));
	}

	/// <summary>Yaw (degrees) that faces from `from` toward `to` on the ground plane.</summary>
	public static float YawToward(Vector3 from, Vector3 to) => MathF.Atan2(to.X - from.X, to.Z - from.Z) * 180f / MathF.PI;

	/// <summary>The game camera's VERTICAL fov in degrees: the stage fov is the engine's 16:9 horizontal fov unless `vertical`.</summary>
	public static float GameVerticalFov(float fov, bool vertical) => vertical ? fov : 2f * MathF.Atan(MathF.Tan(fov * MathF.PI / 360f) * 9f / 16f) * 180f / MathF.PI;

	/// <summary>The 16:9 frame inside a w x h view (letterbox / pillarbox) and the viewport's vertical fov that shows the game's vertical fov inside it.</summary>
	public static (double X, double Y, double W, double H, float ViewVFov) Frame169(double w, double h, float gameVFov)
	{
		double fw = w, fh = w * 9.0 / 16.0;
		if (fh > h)
		{
			fh = h;
			fw = h * 16.0 / 9.0;
		}
		float tv = MathF.Tan(gameVFov * MathF.PI / 360f) * (float)(h / fh);
		return ((w - fw) / 2, (h - fh) / 2, fw, fh, 2f * MathF.Atan(tv) * 180f / MathF.PI);
	}

	// ------------------------------------------------------------------ the layout lines (customize_stage.c "Scene Editor layout")

	private static string F3(float v) => v.ToString("0.000", CultureInfo.InvariantCulture);

	private static string F2(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);

	/// <summary>The absolute lines of the scene, as editor_menu_stage.py import writes them; null + `missing` when a marker is gone.</summary>
	public static List<string>? Lines(Params p, IEnumerable<Spawner> spawners, out string missing)
	{
		Dictionary<string, Spawner> by = new Dictionary<string, Spawner>(StringComparer.Ordinal);
		foreach (Spawner s in spawners)
		{
			by.TryAdd(s.SpawnerName ?? "", s);
		}
		// (a light deleted in the editor = that light OFF: the user deleted lights 1 / 2 on ; models + camera are required)
		missing = string.Join(", ", new[] { Model0, Model1, CameraName }.Where(n => !by.ContainsKey(n)));
		if (missing.Length > 0)
		{
			return null;
		}
		int sc = p.Scene;
		List<string> o = new List<string>();
		for (int k = 0; k < 2; k++)
		{
			Spawner m = by[k == 0 ? Model0 : Model1];
			o.Add($"model {sc} {k} {F3(m.Position.X)} {F3(m.Position.Y)} {F3(m.Position.Z)} {F2(YawPitch(m.EffectiveRotationQuaternion).Yaw)}");
		}
		Spawner c = by[CameraName];
		var (cy, cp) = YawPitch(c.EffectiveRotationQuaternion);
		o.Add($"camera {sc} {F3(c.Position.X)} {F3(c.Position.Y)} {F3(c.Position.Z)} {F2(cy)} {F2(cp)} {F2(p.Fov)}");
		for (int i = 0; i < 3; i++)
		{
			Vector3 a, t;
			if (i == 1 && by.TryGetValue(LightName(0), out Spawner? k0) && RimLight(k0.Position, by[Model0].Position, out a, out t))
			{
				// the rim follows light 0 ; the game derives the same place itself (customize_stage.c czs_lights)
			}
			else if (i == 2 || i == 1 || !by.TryGetValue(LightName(i), out Spawner? ls) || !by.TryGetValue(AimName(i), out Spawner? ts))
			{
				o.Add($"wlight {sc} {i} 0 0 0 0 0 0 0 0 0 0 0 0");      // intensity 0 = off in the game (light 2: never lit, )
				continue;
			}
			else
			{
				a = ls.Position; t = ts.Position;
			}
			LightParams l = p.Lights[i];
			o.Add($"wlight {sc} {i} {F3(a.X)} {F3(a.Y)} {F3(a.Z)} {F3(t.X)} {F3(t.Y)} {F3(t.Z)} {F3(l.R)} {F3(l.G)} {F3(l.B)} {F2(l.Intensity)} {l.Cone.ToString("0.0", CultureInfo.InvariantCulture)} {(l.Shadow ? 1 : 0)}");
		}
		o.AddRange(PoseLines(p));
		return o;
	}

	/// <summary>"spose &lt;scene&gt; &lt;slot&gt; &lt;clip&gt;" per stage model with a pose (slot 0 = the front stand place, 1 = the back one): the game
	/// holds that clip on whatever model stands in that place of that menu scene, and a faction switch blends each model into the other
	/// place's clip (customize_stage.c).</summary>
	public static List<string> PoseLines(Params p)
	{
		List<string> o = new List<string>();
		int sc = p.Scene;
		for (int k = 0; k < p.Models.Length && k < 2; k++)
		{
			if (p.Models[k].Clip.Length > 0)
			{
				o.Add($"spose {sc} {k} {p.Models[k].Clip}");
			}
		}
		return o;
	}

	/// <summary>Numbers of two lines (same keyword / scene / index) within tolerance: metres 0.0015, the rest 0.015.</summary>
	public static bool SameLine(string a, string b)
	{
		string[] x = a.Split(' ', StringSplitOptions.RemoveEmptyEntries), y = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (x.Length != y.Length || x[0] != y[0])
		{
			return false;
		}
		if (x[0] == "fpose" || x[0] == "spose")
		{
			return a.Trim() == b.Trim();
		}
		for (int i = 1; i < x.Length; i++)
		{
			if (!float.TryParse(x[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float u) || !float.TryParse(y[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
			{
				return false;
			}
			float tol = 0.015f;
			if (MathF.Abs(u - v) > tol && !(MathF.Abs(MathF.Abs(u - v) - 360f) < tol))
			{
				return false;
			}
		}
		return true;
	}

	// ------------------------------------------------------------------ guides (line segments: A, B, colour)

	/// <summary>Wireframe spot cone: apex at the light, axis toward the aim point, full angle `coneDeg`, `len` metres long (rim circle + 8 spokes + the axis).</summary>
	public static void Cone(List<(Vector3, Vector3, int)> o, Vector3 apex, Vector3 aim, float coneDeg, float len, int rgb, int segs = 32)
	{
		Vector3 ax = aim - apex;
		if (ax.LengthSquared() < 1e-8f)
		{
			ax = -Vector3.UnitY;
		}
		ax = Vector3.Normalize(ax);
		Vector3 u = Vector3.Normalize(Vector3.Cross(ax, MathF.Abs(ax.Y) > 0.95f ? Vector3.UnitX : Vector3.UnitY));
		Vector3 v = Vector3.Cross(ax, u);
		float half = Math.Clamp(coneDeg, 1f, 170f) * 0.5f * MathF.PI / 180f;
		foreach (float frac in new[] { 1f, 0.7f })
		{
			float h = frac == 1f ? half : MathF.Atan(MathF.Tan(half) * 0.7f);   // outer rim = the cone, inner = the 0.7 x inner cone of customize_stage.c
			float r = len * MathF.Tan(h);
			Vector3 c = apex + ax * len;
			Vector3 prev = c + u * r;
			for (int k = 1; k <= segs; k++)
			{
				float t = k * 2f * MathF.PI / segs;
				Vector3 p = c + (u * MathF.Cos(t) + v * MathF.Sin(t)) * r;
				o.Add((prev, p, rgb));
				prev = p;
				if (frac == 1f && k % (segs / 8) == 0)
				{
					o.Add((apex, p, rgb));
				}
			}
		}
		o.Add((apex, aim, rgb));
	}

	/// <summary>Camera frustum (16:9) `len` metres deep plus a small "up" tick, from a vertical fov.</summary>
	public static void Frustum(List<(Vector3, Vector3, int)> o, Vector3 pos, Quaternion q, float vfovDeg, float len, int rgb)
	{
		Vector3 f = Vector3.Normalize(Forward(q));
		Vector3 right = Vector3.Cross(f, Vector3.UnitY);        // +X is LEFT (right-handed, +Z forward): f x up = screen right
		if (right.LengthSquared() < 1e-6f)
		{
			right = -Vector3.UnitX;
		}
		right = Vector3.Normalize(right);
		Vector3 up = Vector3.Cross(right, f);
		float th = MathF.Tan(vfovDeg * MathF.PI / 360f) * len, tw = th * 16f / 9f;
		Vector3 c = pos + f * len;
		Vector3[] k = { c + up * th + right * tw, c + up * th - right * tw, c - up * th - right * tw, c - up * th + right * tw };
		for (int i = 0; i < 4; i++)
		{
			o.Add((pos, k[i], rgb));
			o.Add((k[i], k[(i + 1) % 4], rgb));
		}
		o.Add((c + up * th, c + up * th * 1.25f, rgb));
		// the thirds of the frame (the page's model areas are measured against it)
		for (int i = 1; i < 3; i++)
		{
			float s = -1f + 2f * i / 3f;
			o.Add((c + right * tw * s + up * th, c + right * tw * s - up * th, rgb));
		}
	}

	/// <summary>Facing arrow on the ground in front of a stand place.</summary>
	public static void Arrow(List<(Vector3, Vector3, int)> o, Vector3 feet, float yawDeg, int rgb)
	{
		float y = yawDeg * MathF.PI / 180f;
		Vector3 f = new Vector3(MathF.Sin(y), 0f, MathF.Cos(y)), r = new Vector3(f.Z, 0f, -f.X);
		Vector3 a = feet + new Vector3(0f, 0.03f, 0f), b = a + f * 0.9f;
		o.Add((a, b, rgb));
		o.Add((b, b - f * 0.25f + r * 0.14f, rgb));
		o.Add((b, b - f * 0.25f - r * 0.14f, rgb));
		// stand circle (0.35 m)
		Vector3 prev = a + r * 0.35f;
		for (int k = 1; k <= 24; k++)
		{
			float t = k * MathF.PI / 12f;
			Vector3 p = a + (r * MathF.Cos(t) + f * MathF.Sin(t)) * 0.35f;
			o.Add((prev, p, rgb));
			prev = p;
		}
	}

	/// <summary>1.75 m stick-figure proxy (head ring, shoulders, arms, hips, legs, a nose tick toward its facing): drawn while the character art is not loaded.</summary>
	public static void Proxy(List<(Vector3, Vector3, int)> o, Vector3 feet, float yawDeg, int rgb)
	{
		float y = yawDeg * MathF.PI / 180f;
		Vector3 f = new Vector3(MathF.Sin(y), 0f, MathF.Cos(y)), l = new Vector3(f.Z, 0f, -f.X);   // l = the body's left (+X at yaw 0)
		Vector3 P(float side, float h, float fwd = 0f) => feet + l * side + Vector3.UnitY * h + f * fwd;
		o.Add((P(0.11f, 0f), P(0.12f, 0.92f), rgb));
		o.Add((P(-0.11f, 0f), P(-0.12f, 0.92f), rgb));
		o.Add((P(0.12f, 0.92f), P(-0.12f, 0.92f), rgb));
		o.Add((P(0f, 0.92f), P(0f, 1.45f), rgb));
		o.Add((P(0.21f, 1.45f), P(-0.21f, 1.45f), rgb));
		o.Add((P(0.21f, 1.45f), P(0.27f, 0.85f), rgb));
		o.Add((P(-0.21f, 1.45f), P(-0.27f, 0.85f), rgb));
		o.Add((P(0f, 1.45f), P(0f, 1.53f), rgb));
		Vector3 hc = P(0f, 1.64f);
		Vector3 prev = hc + Vector3.UnitY * 0.11f;
		for (int k = 1; k <= 16; k++)
		{
			float t = k * MathF.PI / 8f;
			Vector3 p = hc + (Vector3.UnitY * MathF.Cos(t) + l * MathF.Sin(t)) * 0.11f;
			o.Add((prev, p, rgb));
			prev = p;
		}
		o.Add((P(0f, 1.66f, 0.10f), P(0f, 1.66f, 0.22f), rgb));
		o.Add((P(0f, 0f), P(0f, BodyHeight), rgb));
	}

	/// <summary>Every guide of the stage (models: arrow + proxy when their art is missing; camera: frustum; lights: cone + aim line).</summary>
	/// <summary>The rim light follows light 0 : light 0's offset from the front model's chest (feet + 1.35 m), mirrored through the
	/// chest on the ground plane, 25 cm higher; aimed at the upper back (chest + 0.15 m). Same formula as customize_stage.c czs_lights.</summary>
	public static bool RimLight(Vector3 key, Vector3 frontFeet, out Vector3 pos, out Vector3 aim)
	{
		Vector3 c = frontFeet + new Vector3(0f, 1.35f, 0f);
		pos = new Vector3(2f * c.X - key.X, key.Y + 0.25f, 2f * c.Z - key.Z);
		aim = c + new Vector3(0f, 0.15f, 0f);
		return true;
	}

	public static List<(Vector3, Vector3, int)> Guides(Params p, IEnumerable<Spawner> spawners, Func<Spawner, bool> hasArt, bool fovVertical, Spawner? selected, bool camera = true)
	{
		List<(Vector3, Vector3, int)> o = new List<(Vector3, Vector3, int)>();
		Dictionary<string, Spawner> by = new Dictionary<string, Spawner>(StringComparer.Ordinal);
		foreach (Spawner s in spawners)
		{
			by.TryAdd(s.SpawnerName ?? "", s);
		}
		for (int k = 0; k < 2; k++)
		{
			if (by.TryGetValue(k == 0 ? Model0 : Model1, out Spawner? m))
			{
				int col = k == 0 ? 0xFFD24A : 0x9AD0FF;
				float yaw = YawPitch(m.EffectiveRotationQuaternion).Yaw;
				Arrow(o, m.Position, yaw, col);
				if (!hasArt(m))
				{
					Proxy(o, m.Position, yaw, col);
				}
			}
		}
		if (camera && by.TryGetValue(CameraName, out Spawner? c))
		{
			Frustum(o, c.Position, c.EffectiveRotationQuaternion, GameVerticalFov(p.Fov, fovVertical), 1.2f, 0xFFFFFF);
			if (by.TryGetValue(Model0, out Spawner? m0))
			{
				o.Add((c.Position, m0.Position + Vector3.UnitY * 1.2f, 0x707070));
			}
		}
		for (int i = 0; i < 2; i++)          // (light 2 is never lit: )
		{
			Vector3 ap, tp;
			bool sel;
			if (i == 1)
			{
				if (!by.TryGetValue(LightName(0), out Spawner? k0) || !by.TryGetValue(Model0, out Spawner? f0) || !RimLight(k0.Position, f0.Position, out ap, out tp))
				{
					continue;
				}
				sel = selected != null && ReferenceEquals(selected, k0);
			}
			else
			{
				if (!by.TryGetValue(LightName(i), out Spawner? a) || !by.TryGetValue(AimName(i), out Spawner? t))
				{
					continue;
				}
				ap = a.Position; tp = t.Position;
				sel = selected != null && (ReferenceEquals(selected, a) || ReferenceEquals(selected, t));
			}
			LightParams l = p.Lights[i];
			int col = l.Intensity > 0f ? l.Rgb24 : 0x505050;
			Cone(o, ap, tp, l.Cone, sel ? 6f : MathF.Min(6f, MathF.Max(1.5f, Vector3.Distance(ap, tp) * 1.4f)), col, sel ? 40 : 24);
			// aim cross
			o.Add((tp - Vector3.UnitX * 0.12f, tp + Vector3.UnitX * 0.12f, col));
			o.Add((tp - Vector3.UnitY * 0.12f, tp + Vector3.UnitY * 0.12f, col));
			o.Add((tp - Vector3.UnitZ * 0.12f, tp + Vector3.UnitZ * 0.12f, col));
		}
		return o;
	}
}
