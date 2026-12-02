using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Test hook: T2R_EDITOR_SELFTEST=project with T2R_EDITOR_QUIET=1, T2R_EDITOR_OPENMAP and T2R_EDITOR_PROJECTDIR (an empty scratch folder).
/// Runs the Project window's scene side (prefabs, materials) without any dialog or menu and writes logs\selftest-project.txt.
/// "project test: shot NAME" lines in the log mark the moments to capture.
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunProjectTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "project" || _viewport == null || _project == null)
		{
			return false;
		}
		string? scratch = Environment.GetEnvironmentVariable("T2R_EDITOR_PROJECTDIR");
		if (string.IsNullOrEmpty(scratch))
		{
			return false;   // never on the real Project folder
		}
		List<string> rep = new List<string>();
		int fails = 0;
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "ok   " : "FAIL ") + what);
			fails += ok ? 0 : 1;
		}
		bool started = false;
		int step = 0;
		Spawner? pf = null, prop = null;
		MapItem? item = null;
		string mat = "";
		string group = "";
		string out1 = Path.Combine(scratch, "..", "project-test-out.pak");
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
		t.Tick += (_, _) =>
		{
			try
			{
				switch (step++)
				{
				case 0:
				{
					string? lp = ProjectStore.Files().FirstOrDefault(f => ProjectStore.KindOf(f) == ProjectFileKind.LevelPrefab);
					Check(lp != null, "a saved level prefab shows up in the Project: " + lp);
					Check(_project!.AllAssets.Any(a => a.File == lp), "the Project panel lists it");
					Vector3 at = _viewport!.GetPlacementPosition();
					int n0 = _document.Spawners.Count;
					if (lp != null)
					{
						PlaceAsset("file:" + lp, null);
						pf = _document.Spawners.LastOrDefault();
						Check(_document.Spawners.Count == n0 + 1 && LevelPrefabs.IsArt(pf?.ArtGroup), $"placed: {pf?.SpawnerName} art {pf?.ArtGroup} at {pf?.Position}");
					}
					PlaceAsset("art:barrel-wood-hvk", null);
					prop = _document.Spawners.Last();
					prop.Position = at + new Vector3(2, 0, 0);
					PlaceAsset("preset:simple", null);
					Spawner two = _document.Spawners.Last();
					two.Position = at + new Vector3(4, 0, 0);
					group = SaveGroupPrefabFile(new List<Spawner> { prop, two }, ProjectStore.DefaultPrefabFolder, "Two Barrels");
					Check(ProjectStore.KindOf(group) == ProjectFileKind.Prefab, "group prefab file is a prefab: " + group);
					int n1 = _document.Spawners.Count;
					PlaceAsset("file:" + group, null);
					List<Spawner> placed = _document.Spawners.Skip(n1).ToList();
					Check(placed.Count == 2 && MathF.Abs((placed[1].Position - placed[0].Position).X - 2f) < 0.01f, $"group prefab places 2 objects 2 m apart ({string.Join(", ", placed.Select(s => s.SpawnerName))})");
					Check(_document.Spawners.Select(s => s.SpawnerName).Distinct().Count() == _document.Spawners.Count, "names stay unique");
					Check(LoadPreviewMeshes("group:" + group + "|1").Count > 0, "group prefab preview has meshes");
					mat = ProjectStore.CreateJson("", "Red.mat", new JObject { ["type"] = "material", ["id"] = "testred", ["color"] = "#E02020", ["texture"] = "" });
					_viewport.SetProjectMaterial(prop, LoadMaterial(mat));
					item = _viewport.MapItems.Where(i => !i.VegCard && i.RecordOffset >= 0 && i.Instances.Count > 0).OrderBy(i => (i.Center - at).Length()).FirstOrDefault(i => i.Size.Length() is > 1f and < 8f);
					if (item != null)
					{
						_viewport.SetProjectMaterial(item, LoadMaterial(mat));
					}
					SaveMaterialUse();
					Check(ProjectStore.State()["materials"]?[_sceneKey ?? ""]?["s:" + prop.SpawnerName] != null, "material use saved with the scene");
					_project.Reveal(group);
					Check(_project.CurrentFolderRel == ProjectStore.DefaultPrefabFolder, "Reveal opens the folder: " + _project.CurrentFolderRel);
					_viewport.CameraController.Frame(new Egodystonic.TinyFFR.Location(at.X, at.Y + 1, at.Z), 4f);
					_document.Select(null);
					Log.Info("project test: shot shaded");
					break;
				}
				case 1:
					Check(pf != null && _viewport!.MarkerHasArt(pf), "level prefab is drawn with its meshes");
					_viewport!.SetDrawMode(SceneDrawMode.Textured);
					t.Interval = TimeSpan.FromSeconds(20);
					break;
				case 2:
					Check(pf != null && _viewport!.TexturedParts(pf) > 1, $"level prefab is drawn with {(pf != null ? _viewport!.TexturedParts(pf) : 0)} textured parts");
					Check(prop != null && _viewport!.TexturedParts(prop) == 0 && _viewport.MaterialOf(prop) != null, "an object with a Project material keeps that instead");
					_document.Select(pf);
					Log.Info("project test: shot textured");
					t.Interval = TimeSpan.FromSeconds(6);
					break;
				case 3:
				{
					_viewport!.SetDrawMode(SceneDrawMode.Shaded);
					if (pf != null)
					{
						pf.RotationEuler = new Vector3(0, 30, 0);
					}
					WritePackage(out1);
					PackageContent? c = PackageReader.ParsePackage(File.ReadAllBytes(out1));
					Spawner? back = c?.Spawners.FirstOrDefault(s => s.SpawnerName == pf?.SpawnerName);
					Check(back != null && LevelPrefabs.IsArt(back.ArtGroup), $"saved pak has the prefab marker: {back?.SpawnerName} {back?.ArtGroup} rot {back?.EffectiveRotationQuaternion}");
					ProjectStore.Rename(group, "Barrels");
					string f = ProjectStore.CreateFolder("", "Sub");
					ProjectStore.Move("Exported Prefabs/Barrels.prefab", f);
					_project!.ReloadProject();
					Check(_project.AllAssets.Any(a => a.File == "Sub/Barrels.prefab"), "rename + move shows in the panel");
					_matPending["s:" + prop!.SpawnerName] = "testred";
					_viewport.SetProjectMaterial(prop, null);
					ResolveMaterialUse();
					Check(_viewport.MaterialOf(prop) != null, "saved material comes back on the object");
					NewSceneAsset("Sub");
					Check(File.Exists(ProjectStore.Full("Sub/New Scene.pak")), "new scene file");
					Log.Info("project test: shot renaming");
					break;
				}
				case 4:
				{
					// the right-click menus, clicked without opening them (an open menu takes the keyboard)
					void Click(ItemsControl m, params string[] path)
					{
						MenuItem? mi = null;
						ItemsControl at = m;
						foreach (string h in path)
						{
							mi = at.Items.OfType<MenuItem>().FirstOrDefault(i => (string)i.Header == h);
							if (mi == null)
							{
								Check(false, "menu entry missing: " + string.Join(" > ", path));
								return;
							}
							at = mi;
						}
						Check(mi!.IsEnabled, "menu entry enabled: " + string.Join(" > ", path));
						mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
					}
					_project!.Reveal("Sub/Barrels.prefab");
					ContextMenu fm = _project.FolderMenu("Project/Sub");
					rep.Add("     folder menu: " + string.Join(" | ", fm.Items.OfType<MenuItem>().Select(i => i.Header + (i.Items.Count > 0 ? " > " + string.Join(", ", i.Items.OfType<MenuItem>().Select(x => x.Header + (x.IsEnabled ? "" : " (off)"))) : "") + (i.IsEnabled ? "" : " (off)"))));
					Click(fm, "Create", "Folder");
					Click(_project.FolderMenu("Project/Sub"), "Create", "Material");
					Click(_project.FolderMenu("Project/Sub"), "Create", "Text Note");
					Click(_project.FolderMenu("Project/Sub"), "Create", "Scene");
					string[] made = Directory.GetFileSystemEntries(ProjectStore.Full("Sub")).Select(Path.GetFileName).ToArray()!;
					rep.Add("     Sub now holds: " + string.Join(", ", made));
					Check(made.Contains("New Folder") && made.Any(n => n.EndsWith(".mat")) && made.Any(n => n.EndsWith(".txt") || n.EndsWith(".md")) && made.Count(n => n.EndsWith(".pak")) == 2, "folder, material, text note and scene were made");
					AssetEntry? ba = _project.AllAssets.FirstOrDefault(a => a.File == "Sub/Barrels.prefab");
					Check(ba != null, "prefab is listed");
					if (ba != null)
					{
						_project.Reveal(ba.File!);
						rep.Add("     prefab menu: " + string.Join(" | ", _project.AssetMenu(ba).Items.OfType<MenuItem>().Select(i => i.Header + (i.IsEnabled ? "" : " (off)"))));
						Click(_project.AssetMenu(ba), "Duplicate");
						Check(ProjectStore.Files().Count(f => f.StartsWith("Sub/Barrels")) == 2, "duplicate made a second prefab");
					}
					Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
					{
						(string Folder, string Name)? got = AskPrefabTarget("Level object: test", "my-prefab", ProjectStore.DefaultPrefabFolder, ".prefab");
						Check(got is { Folder: "Exported Prefabs", Name: "renamed-prefab" }, $"save window answered: {got?.Folder} / {got?.Name}");
					}));
					Log.Info("project test: shot dialog");
					break;
				}
				case 5:
				{
					Window? d = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == "Save Prefab");
					Check(d != null, "the save window opened");
					if (d != null)
					{
						ComboBox cb = FindAllVisualOrLogical<ComboBox>(d).First();
						Check((string)((ComboBoxItem)cb.SelectedItem).Content == "Project/Exported Prefabs", "it starts at " + ((ComboBoxItem)cb.SelectedItem).Content);
						rep.Add("     folders offered: " + string.Join(", ", cb.Items.OfType<ComboBoxItem>().Select(i => i.Content)));
						FindAllVisualOrLogical<TextBox>(d).First().Text = "renamed-prefab";
						FindAllVisualOrLogical<Button>(d).First(b => b.IsDefault).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
					}
					break;
				}
				default:
					t.Stop();
					rep.Insert(0, fails == 0 ? "PASS" : $"FAIL {fails}");
					File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-project.txt"), rep);
					Log.Info("project test: done " + rep[0]);
					Environment.Exit(fails == 0 ? 0 : 1);
					break;
				}
			}
			catch (Exception ex)
			{
				t.Stop();
				rep.Insert(0, "FAIL exception at step " + (step - 1));
				rep.Add(ex.ToString());
				File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-project.txt"), rep);
				Environment.Exit(1);
			}
		};
		_viewport.MapGeometryCompleted += () =>
		{
			if (!started)
			{
				started = true;
				t.Start();
			}
		};
		return true;
	}
}
