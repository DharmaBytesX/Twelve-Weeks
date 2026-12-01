using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// SDK phase 1: the Customization composer of the Asset Viewer's Characters tab. The CUSTOMIZE lists come from
/// resources/sdk-outfits.json (tools/local/SceneEditor/sdk/sdk_compose.py export = customize_items.table); an outfit is baked by
/// sdk_compose.py bake (Python: editor_pose_bake build_look on the picked items' parts minus their hide lists, virtual joints frozen to the
/// stage bake so every baked clip plays on it) into levelcache/sdk-outfits/&lt;hash&gt;.skin (+ .json: parts, pak files). Read only.
/// </summary>
public static class SdkCompose
{
	public sealed class Row
	{
		public string Label = "";
		public List<string> Parts = new List<string>(), Paks = new List<string>(), Hide = new List<string>(), Missing = new List<string>();
		public bool Hidden;
		public int Tier = 1;

		public override string ToString() => Label + (Hidden ? "   (owner only)" : "") + (Missing.Count > 0 ? "   (pak missing)" : "");
	}

	public sealed class Lists
	{
		public List<string> Cats = new List<string>();
		public Dictionary<string, string> CatLabel = new Dictionary<string, string>();
		public Dictionary<string, string> Factions = new Dictionary<string, string>();
		public Dictionary<string, Dictionary<string, List<Row>>> ByKey = new Dictionary<string, Dictionary<string, List<Row>>>();   // "wlf-m" -> cat -> rows
		public Dictionary<string, Dictionary<string, int>> Defaults = new Dictionary<string, Dictionary<string, int>>();
		public string Source = "";
	}

	public sealed class Result
	{
		public string SkinPath = "";
		public StagePoses.Skin? Skin;
		public JObject? Meta;
		public bool Cached;
		public long Ms;
		public Dictionary<string, string> PakFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	}

	public static string ListsPath => Path.Combine(AppPaths.ResourcesDirectory, "sdk-outfits.json");
	public static string CacheDir => Path.Combine(AppPaths.BaseDirectory, "levelcache", "sdk-outfits");

	public static Lists? Load(out string status)
	{
		if (!File.Exists(ListsPath))
		{
			status = "resources\\sdk-outfits.json is missing (python tools/local/SceneEditor/sdk/sdk_compose.py export)";
			return null;
		}
		JObject o = JObject.Parse(File.ReadAllText(ListsPath));
		Lists l = new Lists { Source = (string?)o["source"] ?? "" };
		l.Cats = o["cats"]?.Select(t => (string)t!).ToList() ?? new List<string>();
		foreach (JProperty p in (o["labels"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
		{
			l.CatLabel[p.Name] = (string?)p.Value ?? p.Name;
		}
		foreach (JProperty p in (o["factions"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
		{
			l.Factions[p.Name] = (string?)p.Value ?? p.Name;
		}
		foreach (JProperty p in (o["defaults"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
		{
			l.Defaults[p.Name] = ((JObject)p.Value).Properties().ToDictionary(q => q.Name, q => (int)q.Value);
		}
		foreach (JProperty key in (o["lists"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
		{
			Dictionary<string, List<Row>> cats = new Dictionary<string, List<Row>>();
			foreach (JProperty c in ((JObject)key.Value).Properties())
			{
				cats[c.Name] = ((JArray)c.Value).Select(t => new Row
				{
					Label = (string?)t["label"] ?? "",
					Parts = t["parts"]?.Select(x => (string)x!).ToList() ?? new List<string>(),
					Paks = t["paks"]?.Select(x => (string)x!).ToList() ?? new List<string>(),
					Hide = t["hide"]?.Select(x => (string)x!).ToList() ?? new List<string>(),
					Missing = t["missing"]?.Select(x => (string)x!).ToList() ?? new List<string>(),
					Hidden = ((int?)t["hid"] ?? 0) != 0,
					Tier = (int?)t["tier"] ?? 1
				}).ToList();
			}
			l.ByKey[key.Name] = cats;
		}
		int n = l.ByKey.Values.Sum(c => c.Values.Sum(r => r.Count));
		status = $"{n} CUSTOMIZE rows ({l.ByKey.Count} lists, from {l.Source})";
		return l;
	}

	/// <summary>sdk_compose.py: env T2R_SDK_COMPOSE, &lt;exe&gt;/sdk, then the dev tree (&lt;exe&gt;/../sdk).</summary>
	public static string? Script()
	{
		foreach (string? c in new[] { Environment.GetEnvironmentVariable("T2R_SDK_COMPOSE"), Path.Combine(AppPaths.BaseDirectory, "sdk", "sdk_compose.py"),
			Path.GetFullPath(Path.Combine(AppPaths.BaseDirectory, "..", "sdk", "sdk_compose.py")) })
		{
			if (!string.IsNullOrEmpty(c) && File.Exists(c))
			{
				return c;
			}
		}
		return null;
	}

	public static string Python() => Environment.GetEnvironmentVariable("T2R_PYTHON") is { Length: > 0 } p ? p : "python";

	public static string PickText(Dictionary<string, int> pick) => string.Join(",", pick.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + "=" + k.Value));

	/// <summary>Bakes (or takes from the cache) the outfit. Blocking: call on a worker thread.</summary>
	public static Result? Bake(string fac, string sex, Dictionary<string, int> pick, string listsSource, out string status)
	{
		Stopwatch sw = Stopwatch.StartNew();
		string? script = Script();
		// (the cache key: the outfit, the lists file and the bake script's version)
		string key = fac + "-" + sex + ":" + PickText(pick) + ":" + listsSource + ":" + File.GetLastWriteTimeUtc(ListsPath).Ticks + ":" + (script != null ? File.GetLastWriteTimeUtc(script).Ticks : 0);
		string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 16).ToLowerInvariant();
		string skin = Path.Combine(CacheDir, $"{fac}-{sex}-{hash}.skin");
		bool cached = File.Exists(skin) && File.Exists(skin + ".json");
		if (!cached)
		{
			if (script == null)
			{
				status = "sdk_compose.py not found (set T2R_SDK_COMPOSE)";
				return null;
			}
			Directory.CreateDirectory(CacheDir);
			ProcessStartInfo psi = new ProcessStartInfo(Python())
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = Path.GetDirectoryName(script)!
			};
			foreach (string a in new[] { "-X", "utf8", script, "bake", "--fac", fac, "--sex", sex, "--pick", PickText(pick), "--out", skin })
			{
				psi.ArgumentList.Add(a);
			}
			try
			{
				using Process p = Process.Start(psi)!;
				var outTask = p.StandardOutput.ReadToEndAsync();
				string err = p.StandardError.ReadToEnd();
				if (!p.WaitForExit(300000))
				{
					try
					{
						p.Kill();
					}
					catch
					{
					}
					status = "bake timed out";
					return null;
				}
				if (p.ExitCode != 0 || !File.Exists(skin))
				{
					string last = err.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? outTask.Result.Trim();
					status = "bake failed: " + last;
					Log.Warn("sdk compose: " + err);
					return null;
				}
			}
			catch (Exception ex)
			{
				status = $"cannot run {Python()}: {ex.Message} (set T2R_PYTHON)";
				return null;
			}
		}
		Result r = new Result { SkinPath = skin, Cached = cached };
		r.Skin = StagePoses.ReadSkin(skin);
		try
		{
			r.Meta = JObject.Parse(File.ReadAllText(skin + ".json"));
			foreach (JProperty p in (r.Meta["pak_files"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
			{
				r.PakFiles[p.Name] = (string?)p.Value ?? "";
			}
		}
		catch (Exception ex)
		{
			Log.Warn("sdk compose: meta: " + ex.Message);
		}
		r.Ms = sw.ElapsedMilliseconds;
		status = "";
		return r;
	}

	/// <summary>The game submesh name of each baked part (meta part_leaves), null when the bake did not write them.</summary>
	public static List<string>? Leaves(Result r) => r.Meta?["part_leaves"] is JArray a && a.Count == (r.Skin?.Parts.Count ?? -1) ? a.Select(t => (string?)t ?? "").ToList() : null;

	/// <summary>A part loader for FromSkin: the mesh groups of the baked paks (mod paks too: their parts are in no actor dictionary), else
	/// <paramref name="fallback"/> (the game archives).</summary>
	public static Func<string, List<MeshData>> Loader(Result r, Func<string, List<MeshData>>? fallback)
	{
		Dictionary<string, PackageContent?> parsed = new Dictionary<string, PackageContent?>(StringComparer.OrdinalIgnoreCase);
		return part =>
		{
			foreach (string f in r.PakFiles.Values)
			{
				if (!parsed.TryGetValue(f, out PackageContent? c))
				{
					try
					{
						c = File.Exists(f) ? PackageReader.ParsePackage(File.ReadAllBytes(f)) : null;
					}
					catch (Exception ex)
					{
						Log.Warn($"sdk compose: {Path.GetFileName(f)}: {ex.Message}");
						c = null;
					}
					parsed[f] = c;
				}
				MeshGroupData? g = c?.MeshGroups?.FirstOrDefault(x => x.Name.Replace("pmCollection0.", "") == part);
				if (g != null && g.Meshes.Count > 0)
				{
					return g.Meshes;
				}
			}
			return fallback?.Invoke(part) ?? new List<MeshData>();
		};
	}

	/// <summary>The colour params of each submesh (bake meta "colours", sdk_compose.py colours) on the drawn parts: garments, skin and
	/// hair are a tint on a grey albedo in game. Same approximation as the CUSTOMIZE cards; the look palette (per-face skin tint) is ApplySkin.
	/// Tinted textures are copies (a texture shared by two submeshes keeps one copy per submesh). Returns the parts changed.</summary>
	public static int ApplyColours(SdkView.Model m, JObject? colours)
	{
		if (colours == null)
		{
			return 0;
		}
		static float S2L(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
		static float L2S(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
		static float[]? Get(JObject c, string k) => c[k] is JArray a && a.Count > 0 ? a.Select(t => (float)t).ToArray() : null;
		Dictionary<MapTexture, (byte[]?, int, int)> maskCache = new Dictionary<MapTexture, (byte[]?, int, int)>();
		byte[] back = Enumerable.Range(0, 4096).Select(i => (byte)Math.Clamp((int)MathF.Round(L2S(i / 4095f) * 255f), 0, 255)).ToArray();
		Dictionary<(byte[], string), byte[]> made = new Dictionary<(byte[], string), byte[]>();
		int n = 0;
		foreach (SdkView.Part p in m.Parts)
		{
			int k = p.Name.IndexOf(" / ", StringComparison.Ordinal);
			if (k < 0 || colours[p.Name.Substring(k + 3)] is not JObject c)
			{
				continue;
			}
			// brows / lashes: no colour map in game, the constant g_baseColor01 (+ the transparency map); the reader's fallback texture
			// (another BaseColor slot) drew them red
			bool constant = Get(c, "g_baseColor01") is { Length: >= 3 } && p.Material?.Slots != null && !p.Material.Slots.ContainsKey("g_tNdFetchBaseColor01Map");
			if (constant)
			{
				p.Tex = null;
			}
			// = the CUSTOMIZE card renderer (tools/models/customize_card_render.py _colour, A/B-checked against the game): saturation on
			// the sRGB colour; then in linear light the overlay tint x 2 weighed by the adjust mask (red), the 01 / 02 multiply tints,
			// brightness 01 / 03 and the final multiplier. (g_baseColorLightness01 is left out, as there.)
			float[]? ov = Get(c, "g_baseColorOverlayTint01");
			Vector3 over = ov is { Length: >= 3 } ? 2f * new Vector3(ov[0], ov[1], ov[2]) : Vector3.One;
			Vector3 mul = Vector3.One;
			foreach (string tk in new[] { "g_baseColorTint01", "g_baseColorTint02" })
			{
				if (Get(c, tk) is { Length: >= 3 } tv)
				{
					mul *= new Vector3(tv[0], tv[1], tv[2]);
				}
			}
			mul *= (Get(c, "g_baseColorBrightness01")?[0] ?? 1f) * (Get(c, "g_baseColorBrightness03")?[0] ?? 1f) * (Get(c, "g_finalBaseColorMultiplier")?[0] ?? 1f);
			float[] sats = new[] { Get(c, "g_baseColorSaturate01")?[0] ?? 0f, Get(c, "g_baseColorSaturate03")?[0] ?? 0f };
			if (over == Vector3.One && mul == Vector3.One && sats.All(x => x == 0f) && !constant)
			{
				continue;
			}
			Vector3 F(Vector3 srgb, float maskW)
			{
				foreach (float sv in sats)
				{
					if (sv != 0f)
					{
						float g = Vector3.Dot(srgb, new Vector3(0.299f, 0.587f, 0.114f));
						srgb = Vector3.Clamp(new Vector3(g) + (srgb - new Vector3(g)) * (1f + sv), Vector3.Zero, Vector3.One);
					}
				}
				Vector3 lin = new Vector3(S2L(srgb.X), S2L(srgb.Y), S2L(srgb.Z));
				Vector3 kk = over * maskW + Vector3.One * (1f - maskW);
				return Vector3.Clamp(lin * kk * mul, Vector3.Zero, Vector3.One);
			}
			if (p.Tex != null)
			{
				string leaf = p.Name.Substring(k + 3);
				if (!made.TryGetValue((p.Tex, leaf), out byte[]? t))
				{
					byte[] src = p.Tex;
					var (mk, mw, mh) = SdkView.LoadTexture(p.Material?.AdjustMask, Math.Max(p.TW, p.TH), maskCache);
					t = new byte[src.Length];
					for (int i = 0; i + 3 < src.Length; i += 4)
					{
						float w = 1f;
						if (mk != null && mw > 0 && mh > 0 && p.TW > 0)
						{
							int px = (i / 4) % p.TW, py = (i / 4) / p.TW;
							int mi = ((py * mh / Math.Max(1, p.TH)) * mw + px * mw / p.TW) * 4;
							w = mi + 3 < mk.Length ? mk[mi] / 255f : 1f;
						}
						Vector3 v = F(new Vector3(src[i] / 255f, src[i + 1] / 255f, src[i + 2] / 255f), w);
						t[i] = back[(int)(v.X * 4095f)];
						t[i + 1] = back[(int)(v.Y * 4095f)];
						t[i + 2] = back[(int)(v.Z * 4095f)];
						t[i + 3] = src[i + 3];
					}
					made[(p.Tex, leaf)] = t;
				}
				p.Tex = t;
			}
			else
			{
				float[]? bc = Get(c, "g_baseColor01");
				Vector3 srgb = bc is { Length: >= 3 } ? new Vector3(L2S(bc[0]), L2S(bc[1]), L2S(bc[2])) : p.Base;
				Vector3 v = F(srgb, 1f);
				p.Base = new Vector3(L2S(v.X), L2S(v.Y), L2S(v.Z));
			}
			n++;
		}
		return n;
	}

	/// <summary>The look's skin colour (bake meta "skin": the game palette colour of the picked face, sdk_compose.py skin_colours) on the
	/// materials the engine tints with it: the ones with an instance tint mask slot (the kit hands, the ported skin cards). The mask is
	/// near 1 over the whole texture (alpha 0.84 .. 1), so the linear texture is multiplied by the colour. Returns the parts changed.</summary>
	public static int ApplySkin(SdkView.Model m, JToken? skin)
	{
		if (skin is not JArray a || a.Count < 3)
		{
			return 0;
		}
		Vector3 rgb = new Vector3((float)a[0], (float)a[1], (float)a[2]);
		static float S2L(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
		static float L2S(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
		byte[] lut(float k) => Enumerable.Range(0, 256).Select(i => (byte)Math.Clamp((int)MathF.Round(L2S(Math.Min(1f, S2L(i / 255f) * k)) * 255f), 0, 255)).ToArray();
		byte[] lr = lut(rgb.X), lg = lut(rgb.Y), lb = lut(rgb.Z);
		Dictionary<byte[], byte[]> made = new Dictionary<byte[], byte[]>(ReferenceEqualityComparer.Instance);
		int n = 0;
		foreach (SdkView.Part p in m.Parts)
		{
			if (p.Material?.Slots == null || !p.Material.Slots.ContainsKey("g_tNdFetchInstanceTintMask01Map"))
			{
				continue;
			}
			if (p.Tex != null)
			{
				if (!made.TryGetValue(p.Tex, out byte[]? t))
				{
					byte[] src = p.Tex;
					t = new byte[src.Length];
					for (int i = 0; i + 3 < src.Length; i += 4)
					{
						t[i] = lr[src[i]];
						t[i + 1] = lg[src[i + 1]];
						t[i + 2] = lb[src[i + 2]];
						t[i + 3] = src[i + 3];
					}
					made[src] = t;
				}
				p.Tex = t;
			}
			else
			{
				p.Base = new Vector3(L2S(S2L(p.Base.X) * rgb.X), L2S(S2L(p.Base.Y) * rgb.Y), L2S(S2L(p.Base.Z) * rgb.Z));
			}
			n++;
		}
		return n;
	}

	/// <summary>Parts a CPU preview cannot draw as the game does start hidden (still listed, a tick shows them): glass (gas mask visors:
	/// no colour map, see-through in game) and alpha-blended shells whose transparency map is not in the pak (stubble, brows of the
	/// face-fit heads: drawn solid they cover the face). Returns the parts hidden.</summary>
	public static int HideUndrawable(SdkView.Model m)
	{
		int n = 0;
		foreach (SdkView.Part p in m.Parts)
		{
			string mat = p.Material?.Name ?? "";
			if (mat.Contains("glass", StringComparison.OrdinalIgnoreCase) || (p.Material?.AlphaTested == true && p.Op == null))
			{
				p.Visible = false;
				n++;
			}
		}
		return n;
	}
}
