using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using TLOUSceneEditor.Core;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// Inspector for a Project asset (Unity: click an asset, the Inspector shows it with the preview at the bottom). Header (icon, name, kind),
/// info rows, Place / Apply buttons, and the preview pane: the art group's meshes in a WPF 3D view, drag to orbit, wheel to zoom, double-click resets.
/// </summary>
public sealed class AssetInspector : DockPanel
{
	private readonly TextBlock _name = new TextBlock();
	private readonly TextBlock _kind = new TextBlock();
	private readonly StackPanel _info = new StackPanel();
	private readonly ContentControl _icon = new ContentControl();
	private readonly Button _place, _apply;
	private readonly Viewport3D _view = new Viewport3D();
	private readonly TextBlock _previewNote = new TextBlock();
	private readonly TextBlock _previewStats = new TextBlock();
	private readonly ModelVisual3D _model = new ModelVisual3D();
	private readonly PerspectiveCamera _cam = new PerspectiveCamera { FieldOfView = 30 };
	private AssetEntry? _entry;
	private double _yaw = 215, _pitch = 22, _dist = 4.3;
	private Point _last;
	private bool _orbit;
	private int _loadId;

	/// <summary>More controls for an asset (the material editor, a texture's image), null = none.</summary>
	public Func<AssetEntry, UIElement?>? ExtraFor;

	public event Action<AssetEntry>? OpenRequested;
	public event Action<AssetEntry>? AssignRequested;
	public event Action<string>? PlaceRequested;
	public event Action<string>? ApplyRequested;

	public AssetInspector()
	{
		Background = U.B(U.Panel);
		TextElement.SetForeground(this, U.B(U.Text));
		LastChildFill = true;

		// header like Unity's asset header: big icon, name, type line
		DockPanel head = new DockPanel { Margin = new Thickness(8, 8, 8, 6) };
		_icon.Width = 36;
		_icon.Height = 36;
		_icon.Margin = new Thickness(0, 0, 8, 0);
		DockPanel.SetDock(_icon, Dock.Left);
		head.Children.Add(_icon);
		StackPanel nm = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
		_name.FontSize = 13;
		_name.FontWeight = FontWeights.SemiBold;
		_name.TextTrimming = TextTrimming.CharacterEllipsis;
		_kind.FontSize = 11;
		_kind.Foreground = U.B(U.TextDim);
		nm.Children.Add(_name);
		nm.Children.Add(_kind);
		head.Children.Add(nm);
		Border headB = new Border { Child = head, BorderBrush = U.B(U.Line), BorderThickness = new Thickness(0, 0, 0, 1), Background = U.B(U.PanelBar) };
		DockPanel.SetDock(headB, Dock.Top);
		Children.Add(headB);

		StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 8, 8, 4) };
		_place = new Button { Style = U.SceneButton, Content = U.Content(U.Glyph("", 12), "Place at View Centre"), Padding = new Thickness(8, 2, 8, 2) };
		_place.Click += (_, _) =>
		{
			if (_entry == null)
			{
				return;
			}
			if (Opens(_entry))
			{
				OpenRequested?.Invoke(_entry);
			}
			else if (_entry.Kind == AssetKind.Material)
			{
				AssignRequested?.Invoke(_entry);
			}
			else
			{
				PlaceRequested?.Invoke(_entry.Id);
			}
		};
		_apply = new Button { Style = U.SceneButton, Content = U.Content(U.Glyph("", 12), "Apply to Selection"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Set the selected objects' Art Group to this art group" };
		_apply.Click += (_, _) => { if (_entry != null && _entry.Id.StartsWith("art:", StringComparison.Ordinal)) ApplyRequested?.Invoke(_entry.Id.Substring(4)); };
		buttons.Children.Add(_place);
		buttons.Children.Add(_apply);
		DockPanel.SetDock(buttons, Dock.Top);
		Children.Add(buttons);
		_info.Margin = new Thickness(8, 4, 8, 4);
		DockPanel.SetDock(_info, Dock.Top);
		Children.Add(_info);

		// preview pane (bottom, Unity: header bar with the name, then the dark preview area)
		DockPanel pv = new DockPanel { Height = 300 };
		Border pvHead = new Border { Height = 22, Background = U.B(U.PanelBar), BorderBrush = U.B(U.Line), BorderThickness = new Thickness(0, 1, 0, 1), Padding = new Thickness(8, 0, 8, 0) };
		DockPanel ph = new DockPanel();
		_previewStats.FontSize = 11;
		_previewStats.Foreground = U.B(U.TextDim);
		_previewStats.VerticalAlignment = VerticalAlignment.Center;
		DockPanel.SetDock(_previewStats, Dock.Right);
		ph.Children.Add(_previewStats);
		ph.Children.Add(new TextBlock { Text = "Preview", FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
		pvHead.Child = ph;
		DockPanel.SetDock(pvHead, Dock.Top);
		pv.Children.Add(pvHead);
		Grid area = new Grid
		{
			Background = new RadialGradientBrush(Color.FromRgb(0x56, 0x56, 0x56), Color.FromRgb(0x2E, 0x2E, 0x2E)) { RadiusX = 0.8, RadiusY = 0.8 },
			ClipToBounds = true,
			Cursor = Cursors.SizeAll
		};
		_view.Camera = _cam;
		_view.Children.Add(new ModelVisual3D
		{
			Content = new Model3DGroup
			{
				Children =
				{
					new AmbientLight(Color.FromRgb(0x50, 0x50, 0x50)),
					new DirectionalLight(Color.FromRgb(0xE6, 0xE6, 0xE6), new Vector3D(-0.5, -0.8, -0.6)),
					new DirectionalLight(Color.FromRgb(0x50, 0x58, 0x66), new Vector3D(0.6, 0.3, 0.7))
				}
			}
		});
		_view.Children.Add(_model);
		area.Children.Add(_view);
		_previewNote.Foreground = U.B(U.TextDim);
		_previewNote.HorizontalAlignment = HorizontalAlignment.Center;
		_previewNote.VerticalAlignment = VerticalAlignment.Center;
		_previewNote.TextWrapping = TextWrapping.Wrap;
		_previewNote.TextAlignment = TextAlignment.Center;
		_previewNote.Margin = new Thickness(12);
		area.Children.Add(_previewNote);
		area.MouseLeftButtonDown += (_, e) =>
		{
			if (e.ClickCount == 2)
			{
				_yaw = 215;
				_pitch = 22;
				_dist = 4.3;
				UpdateCamera();
				return;
			}
			_orbit = true;
			_last = e.GetPosition(area);
			area.CaptureMouse();
		};
		area.MouseLeftButtonUp += (_, _) => { _orbit = false; area.ReleaseMouseCapture(); };
		area.MouseMove += (_, e) =>
		{
			if (!_orbit)
			{
				return;
			}
			Point p = e.GetPosition(area);
			_yaw -= (p.X - _last.X) * 0.6;
			_pitch = Math.Clamp(_pitch + (p.Y - _last.Y) * 0.4, -85, 85);
			_last = p;
			UpdateCamera();
		};
		area.MouseWheel += (_, e) =>
		{
			_dist = Math.Clamp(_dist * (e.Delta > 0 ? 0.88 : 1.14), 1.1, 12);
			UpdateCamera();
		};
		pv.Children.Add(area);
		DockPanel.SetDock(pv, Dock.Bottom);
		Children.Add(pv);
		Children.Add(new Border());   // fill between the info and the preview
	}

	private static bool Opens(AssetEntry a) => a.Kind is AssetKind.Scene or AssetKind.Texture or AssetKind.Mesh or AssetKind.Text or AssetKind.File;

	private void Row(string label, string value)
	{
		DockPanel r = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
		TextBlock l = new TextBlock { Text = label, Width = 110, Foreground = U.B(U.TextDim), FontSize = 12 };
		DockPanel.SetDock(l, Dock.Left);
		r.Children.Add(l);
		r.Children.Add(new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap });
		_info.Children.Add(r);
	}

	public void Show(AssetEntry a, FrameworkElement icon)
	{
		_entry = a;
		_name.Text = a.Name;
		_icon.Content = icon;
		bool art = a.Id.StartsWith("art:", StringComparison.Ordinal);
		_kind.Text = a.Kind switch
		{
			AssetKind.LevelPrefab => "Prefab (baked level object)",
			AssetKind.GroupPrefab => "Prefab",
			AssetKind.Material => "Material",
			AssetKind.Scene => "Scene",
			AssetKind.Texture => "Texture",
			AssetKind.Mesh => "Mesh file",
			AssetKind.Text => "Text",
			AssetKind.File => "File",
			AssetKind.Folder => "Folder",
			AssetKind.Prefab => "Art group with collision (prefab)",
			AssetKind.Model => "Art group (model)",
			AssetKind.Empty => "Preset: empty position marker",
			AssetKind.Prop => "Preset: simple object",
			AssetKind.NavBlocker => "Preset: nav blocker",
			_ => "Preset: script process"
		};
		_apply.Visibility = art ? Visibility.Visible : Visibility.Collapsed;
		_place.Content = U.Content(U.Glyph("\uE8B7", 12), Opens(a) ? "Open" : a.Kind == AssetKind.Material ? "Assign to Selection" : "Place at View Centre");
		_place.Visibility = a.Kind == AssetKind.Material ? Visibility.Collapsed : Visibility.Visible;
		_place.IsEnabled = !a.Pending;
		_info.Children.Clear();
		Row("Path", a.Folder + "/" + a.Name);
		if (a.Category.Length > 0)
		{
			Row("Category", a.Category);
		}
		string[] parts = a.Detail.Split("  ", StringSplitOptions.RemoveEmptyEntries);
		foreach (string p in parts.Where(p => p != a.Category))
		{
			if (p.StartsWith("collision", StringComparison.Ordinal))
			{
				Row("Collision", p.Length > 10 ? p.Substring(10) : "yes");
			}
			else if (p.EndsWith(" m", StringComparison.Ordinal))
			{
				Row("Size", p);
			}
			else
			{
				Row("Info", p);
			}
		}
		Row("Use", a.Pending ? "It is still being cut out of its level (or that failed: right-click it, Cut Out Again)."
			: a.Kind == AssetKind.Material ? "Drag it onto an object in the Scene view."
			: Opens(a) ? "Double-click in the Project to open it."
			: "Drag into the Scene view, or double-click in the Project to place it.");
		if (ExtraFor?.Invoke(a) is UIElement extra)
		{
			_info.Children.Add(extra);
		}
		LoadPreview(a);
	}

	private void LoadPreview(AssetEntry a)
	{
		int id = ++_loadId;
		_model.Content = null;
		_previewStats.Text = "";
		string? art = a.PreviewArt;
		if (art == null || AssetPreview.MeshLoader == null)
		{
			_previewNote.Text = "No preview for this asset.";
			return;
		}
		_previewNote.Text = "Loading preview...";
		Func<string, List<MeshData>> loader = AssetPreview.MeshLoader;
		Task.Run(() =>
		{
			List<MeshData> meshes;
			try
			{
				meshes = loader(art);
			}
			catch (Exception ex)
			{
				Log.Warn($"preview {art}: {ex.Message}");
				meshes = new List<MeshData>();
			}
			(Model3DGroup? geo, int tris, System.Numerics.Vector3 size) = Build(meshes);
			Dispatcher.BeginInvoke(() =>
			{
				if (id != _loadId)
				{
					return;
				}
				if (geo == null)
				{
					_previewNote.Text = "No mesh found for this art group (not in the game archives, or a sound / logic actor).";
					return;
				}
				_previewNote.Text = "";
				_model.Content = geo;
				_previewStats.Text = $"{tris:N0} tris   {size.X:0.##} x {size.Y:0.##} x {size.Z:0.##} m";
				_yaw = 215;
				_pitch = 22;
				_dist = 4.3;
				UpdateCamera();
			});
		});
	}

	/// <summary>The preview material of a game material: its colour texture (cut-outs transparent), else its plain colour.</summary>
	private static Material PreviewMaterial(MapMaterial? m)
	{
		Brush br = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
		if (m is { ShowsMissing: false })
		{
			var (px, w, h) = m.Albedo != null ? m.Albedo.Preview(512) : (null, 0, 0);
			if (px != null && w > 0 && h > 0)
			{
				byte[] bgra = new byte[w * h * 4];
				byte[]? op = null;
				int ow = 0, oh = 0;
				if (m.AlphaTested && m.Opacity != null)
				{
					(op, ow, oh) = m.Opacity.Preview(512);
				}
				System.Numerics.Vector3 t = m.Tint ?? System.Numerics.Vector3.One;
				for (int y = 0; y < h; y++)
				{
					for (int x = 0; x < w; x++)
					{
						int o = (y * w + x) * 4;
						bgra[o] = (byte)Math.Clamp(px[o + 2] * t.Z, 0, 255);
						bgra[o + 1] = (byte)Math.Clamp(px[o + 1] * t.Y, 0, 255);
						bgra[o + 2] = (byte)Math.Clamp(px[o] * t.X, 0, 255);
						bgra[o + 3] = op == null || op[(y * oh / h * ow + x * ow / w) * 4] * 3 >= 128 ? (byte)255 : (byte)0;
					}
				}
				BitmapSource bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
				bmp.Freeze();
				br = new ImageBrush(bmp) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1), Stretch = Stretch.Fill };
			}
			else
			{
				byte C(float v) => (byte)Math.Clamp(v * 255f, 0f, 255f);
				br = new SolidColorBrush(Color.FromRgb(C(m.BaseColor.X), C(m.BaseColor.Y), C(m.BaseColor.Z)));
			}
		}
		br.Freeze();
		MaterialGroup g = new MaterialGroup();
		g.Children.Add(new DiffuseMaterial(br));
		g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(0x18, 0x18, 0x18)), 25));
		g.Freeze();
		return g;
	}

	/// <summary>Flat-shaded, textured geometry centred and scaled to a unit radius (vertices split per triangle so the facets read like Unity's preview).</summary>
	private static (Model3DGroup?, int, System.Numerics.Vector3) Build(List<MeshData> meshes)
	{
		int tris = meshes.Sum(m => m.Indices.Count / 3);
		if (tris == 0)
		{
			return (null, 0, default);
		}
		System.Numerics.Vector3 lo = new System.Numerics.Vector3(float.MaxValue), hi = new System.Numerics.Vector3(float.MinValue);
		foreach (MeshData m in meshes)
		{
			foreach (System.Numerics.Vector3 v in m.Vertices)
			{
				lo = System.Numerics.Vector3.Min(lo, v);
				hi = System.Numerics.Vector3.Max(hi, v);
			}
		}
		System.Numerics.Vector3 c = (lo + hi) * 0.5f;
		float r = Math.Max(0.01f, (hi - lo).Length() * 0.5f);
		int step = tris > 400000 ? (int)Math.Ceiling(tris / 400000.0) : 1;   // very heavy art: every n-th triangle is enough for a preview
		Model3DGroup all = new Model3DGroup();
		int k = 0;
		foreach (IGrouping<MapMaterial?, MeshData> grp in meshes.SelectMany(x => LayerBlend.Parts(x) ?? new List<MeshData> { x }).GroupBy(x => x.Material))
		{
		Point3DCollection pos = new Point3DCollection();
		Vector3DCollection nrm = new Vector3DCollection();
		PointCollection tex = new PointCollection();
		foreach (MeshData m in grp)
		{
			int n = m.Vertices.Count;
			bool uv = m.UVs != null && m.UVs.Count == n;
			for (int i = 0; i + 2 < m.Indices.Count; i += 3, k++)
			{
				if (k % step != 0)
				{
					continue;
				}
				int a = m.Indices[i], b = m.Indices[i + 1], d = m.Indices[i + 2];
				if ((uint)a >= n || (uint)b >= n || (uint)d >= n)
				{
					continue;
				}
				System.Numerics.Vector3 pa = (m.Vertices[a] - c) / r, pb = (m.Vertices[b] - c) / r, pd = (m.Vertices[d] - c) / r;
				System.Numerics.Vector3 fn = System.Numerics.Vector3.Cross(pb - pa, pd - pa);
				if (fn.LengthSquared() < 1e-14f)
				{
					continue;
				}
				fn = System.Numerics.Vector3.Normalize(fn);
				Vector3D vn = new Vector3D(fn.X, fn.Y, fn.Z);
				pos.Add(new Point3D(pa.X, pa.Y, pa.Z));
				pos.Add(new Point3D(pb.X, pb.Y, pb.Z));
				pos.Add(new Point3D(pd.X, pd.Y, pd.Z));
				nrm.Add(vn);
				nrm.Add(vn);
				nrm.Add(vn);
				foreach (int vi in new[] { a, b, d })
				{
					tex.Add(uv ? new Point(m.UVs![vi].X, m.UVs[vi].Y) : new Point(0, 0));
				}
			}
		}
		if (pos.Count > 0)
		{
			Material mat = PreviewMaterial(grp.Key);
			GeometryModel3D gm = new GeometryModel3D(new MeshGeometry3D { Positions = pos, Normals = nrm, TextureCoordinates = tex }, mat) { BackMaterial = mat };
			gm.Freeze();
			// cut-outs last: WPF's depth buffer hides what is drawn after a transparent pixel
			all.Children.Insert(grp.Key?.AlphaTested == true ? all.Children.Count : 0, gm);
		}
		}
		all.Freeze();
		return (all, tris, hi - lo);
	}

	private void UpdateCamera()
	{
		double y = _yaw * Math.PI / 180, p = _pitch * Math.PI / 180;
		Vector3D dir = new Vector3D(Math.Cos(p) * Math.Sin(y), Math.Sin(p), Math.Cos(p) * Math.Cos(y));
		_cam.Position = new Point3D(dir.X * _dist, dir.Y * _dist, dir.Z * _dist);
		_cam.LookDirection = -dir;
		_cam.UpDirection = new Vector3D(0, 1, 0);
	}
}
