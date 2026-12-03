using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor;

public class App : Application
{
	private DateTime _lastRepairReset = DateTime.MinValue;

	private int _recentRepairs;

	public static readonly List<string> StartupPackages = new List<string>();

	private bool _contentLoaded;

	[DllImport("kernel32.dll")]
	private static extern bool AttachConsole(int processId);

	protected override void OnStartup(StartupEventArgs e)
	{
		if (((ReadOnlySpan<string>)e.Args).Contains("--selftest") || ((ReadOnlySpan<string>)e.Args).Contains("--repack") || ((ReadOnlySpan<string>)e.Args).Contains("--make-nav-test"))
		{
			AttachConsole(-1);
		}
		int selfEdges = Array.IndexOf(e.Args, "--selftest-edges");
		if (selfEdges >= 0)
		{
			AttachConsole(-1);
			Shutdown(EdgeSelfTest.Run(selfEdges + 1 < e.Args.Length ? e.Args[selfEdges + 1] : null));
			return;
		}
		int selfStage = Array.IndexOf(e.Args, "--selftest-stage");
		if (selfStage >= 0)
		{
			AttachConsole(-1);
			Shutdown(StageSelfTest.Run(e.Args.Skip(selfStage + 1).ToArray()));
			return;
		}
		int selfImport = Array.IndexOf(e.Args, "--selftest-import");
		if (selfImport >= 0)
		{
			AttachConsole(-1);
			Shutdown(ImportSelfTest.Run(e.Args.Skip(selfImport + 1).Where((string arg) => !arg.StartsWith("--")).ToArray()));
			return;
		}
		if (((ReadOnlySpan<string>)e.Args).Contains("--selftest"))
		{
			int exitCode = SelfTest.Run();
			Shutdown(exitCode);
			return;
		}
		int num = Array.IndexOf(e.Args, "--make-nav-test");
		if (num >= 0)
		{
			int exitCode2 = 1;
			try
			{
				if (num + 1 >= e.Args.Length)
				{
					throw new ArgumentException("usage: --make-nav-test <out.pak>");
				}
				string text = e.Args[num + 1];
				NavMeshDocument navMeshDocument = new NavMeshDocument();
				NavMeshInfo mesh = navMeshDocument.CreateMesh("nav-9001", new Vector3(0f, 0.5f, 0f));
				navMeshDocument.AddPoly(mesh, new Vector3(2f, 0f, 0f));
				Spawner item = new Spawner
				{
					SpawnerName = "custom-nav-test-1",
					ProcessType = T2RProcessTypes.SimpleObject,
					Position = new Vector3(0f, 0.5f, 0f),
					AutoSpawn = true
				};
				PackageWriter.BuildPackage(text, new List<Spawner> { item }, navMeshDocument.Meshes);
				Pak68Generator.Generate(text, new List<Spawner> { item });
				Console.WriteLine("nav test pak written: " + text + " (mesh nav-9001, 2 connected polys)");
				exitCode2 = 0;
			}
			catch (Exception ex)
			{
				Console.WriteLine("make-nav-test failed: " + ex.Message);
			}
			Shutdown(exitCode2);
			return;
		}
		int num2 = Array.IndexOf(e.Args, "--repack");
		if (num2 >= 0)
		{
			int exitCode3 = 1;
			try
			{
				if (num2 + 2 >= e.Args.Length)
				{
					throw new ArgumentException("usage: --repack <in.pak> <out.pak>");
				}
				string path = e.Args[num2 + 1];
				string text2 = e.Args[num2 + 2];
				byte[] array = File.ReadAllBytes(path);
				if (array.Length >= 4 && BitConverter.ToUInt32(array, 0) == 2685)
				{
					throw new InvalidDataException("t1x paks cannot be round-tripped: the writer would emit a t2r container and drop nav/region content");
				}
				PackageContent packageContent = PackageReader.ParsePackage(array) ?? throw new InvalidDataException("not a supported pak");
				if (packageContent.Spawners == null && packageContent.NavMeshes == null && packageContent.RegionTree == null)
				{
					throw new InvalidDataException("not a level pak: no spawners/nav meshes/region tree (geometry paks cannot be repacked)");
				}
				PackageWriter.BuildPackage(text2, packageContent.Spawners ?? new List<Spawner>(), packageContent.NavMeshes, packageContent.RegionTree, packageContent.LevelInfo, packageContent.FeatureDb);
				Console.WriteLine($"repacked: {packageContent.Spawners?.Count ?? 0} spawners, {packageContent.NavMeshes?.Count ?? 0} nav meshes, {packageContent.RegionTree?.Regions.Count ?? 0} regions -> {text2}");
				exitCode3 = 0;
			}
			catch (Exception ex2)
			{
				Console.WriteLine("repack failed: " + ex2.Message);
			}
			Shutdown(exitCode3);
			return;
		}
		StartupPackages.AddRange(e.Args.Where((string arg) => arg.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) && File.Exists(arg)));
		PoolWatch.Start();
		base.DispatcherUnhandledException += delegate(object _, DispatcherUnhandledExceptionEventArgs args)
		{
			if (IsRenderWalkFailure(args.Exception))
			{
				Log.Info("WPF render-walk: " + args.Exception);
			}
			if (IsRenderWalkFailure(args.Exception) && TryRepairTextVisuals())
			{
				args.Handled = true;
			}
			else
			{
				Log.Error($"Unhandled dispatcher exception: {args.Exception}");
			}
		};
		AppDomain.CurrentDomain.UnhandledException += delegate(object _, UnhandledExceptionEventArgs args)
		{
			Log.Error($"Unhandled exception: {args.ExceptionObject}");
		};
		base.OnStartup(e);
		StartUiWatchdog();
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") == "lm")
		{
			Environment.Exit(LmSelfTest.Run(Environment.GetEnvironmentVariable("T2R_EDITOR_TEXPAK") ?? ""));
			return;
		}
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") == "dccimport")   // DCC bridge: import check of DCC app files
		{
			Environment.Exit(DccSelfTest.RunImport(Environment.GetEnvironmentVariable("T2R_DCC_FILE") ?? ""));
			return;
		}
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") == "dcc")   // DCC bridge (DccSelfTest.cs)
		{
			Environment.Exit(DccSelfTest.Run(Environment.GetEnvironmentVariable("T2R_EDITOR_TEXPAK") ?? ""));
			return;
		}
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") == "sdk")   // SDK phase 1 Asset Viewer (SdkSelfTest.cs)
		{
			Environment.Exit(SdkSelfTest.Run());
			return;
		}
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") == "tex")
		{
			Environment.Exit(TexSelfTest.Run(Environment.GetEnvironmentVariable("T2R_EDITOR_TEXPAK") ?? ""));
			return;
		}
		// T2R_EDITOR_QUIET=1: open without taking the foreground (test launches while someone is using the PC)
		MainWindow mw = new MainWindow();
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") == "1")
		{
			// quiet test launch: never take focus (WPF refuses a maximized window that is not activated, so a fixed normal window)
			mw.ShowActivated = false;
			mw.WindowState = WindowState.Normal;
			mw.WindowStartupLocation = WindowStartupLocation.Manual;
			mw.Left = 0;
			mw.Top = 0;
			mw.Width = 1720;
			mw.Height = 1000;
		}
		mw.Show();
	}

	private static long _uiHeartbeatTicks = Stopwatch.GetTimestamp();

	/// <summary>Diagnostics only: if the UI thread stops pumping for 5 s, log which step (last PHASE) it was in so a hang names its cause.</summary>
	private void StartUiWatchdog()
	{
		DispatcherTimer beat = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, delegate
		{
			System.Threading.Interlocked.Exchange(ref _uiHeartbeatTicks, Stopwatch.GetTimestamp());
		}, base.Dispatcher);
		beat.Start();
		System.Threading.Thread watchdog = new System.Threading.Thread(() =>
		{
			bool reported = false;
			while (true)
			{
				System.Threading.Thread.Sleep(1000);
				double stalled = (Stopwatch.GetTimestamp() - System.Threading.Interlocked.Read(ref _uiHeartbeatTicks)) / (double)Stopwatch.Frequency;
				if (stalled > 5.0 && !reported)
				{
					reported = true;
					Log.Error($"UI thread has not responded for {stalled:F0} s. Last step: {Log.LastPhaseText}");
				}
				else if (stalled < 1.0 && reported)
				{
					reported = false;
					Log.Info("UI thread responsive again.");
				}
			}
		})
		{
			IsBackground = true,
			Name = "UI watchdog"
		};
		watchdog.Start();
	}

	private static bool IsRenderWalkFailure(Exception exception)
	{
		string stackTrace = exception.StackTrace;
		if (stackTrace != null)
		{
			if (!stackTrace.Contains("DrawingContextWalk"))
			{
				return stackTrace.Contains("GetContentBounds");
			}
			return true;
		}
		return false;
	}

	private bool TryRepairTextVisuals()
	{
		DateTime utcNow = DateTime.UtcNow;
		if ((utcNow - _lastRepairReset).TotalSeconds > 2.0)
		{
			_lastRepairReset = utcNow;
			_recentRepairs = 0;
		}
		if (++_recentRepairs > 8)
		{
			return false;
		}
		try
		{
			List<Visual> list = new List<Visual>();
			foreach (Window window in base.Windows)
			{
				CollectCorruptVisuals(window, list);
			}
			Log.Info("WPF render-walk failure; visuals with unreadable drawings: " + (list.Count == 0 ? "(none found)" : string.Join(", ", list.Select((Visual v) => v.GetType().Name + ((v as System.Windows.FrameworkElement)?.Name is { Length: > 0 } n ? "#" + n : "")).Distinct().Take(8))));
			int num = 0;
			foreach (Visual item in list)
			{
				DependencyObject dependencyObject = item;
				while (dependencyObject != null && !(dependencyObject is TextBoxBase))
				{
					dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
				}
				if (dependencyObject is TextBoxBase { Template: var template } textBoxBase)
				{
					textBoxBase.Template = null;
					textBoxBase.ApplyTemplate();
					textBoxBase.Template = template;
					textBoxBase.ApplyTemplate();
					num++;
					continue;
				}
				DependencyObject dependencyObject2 = item;
				while (dependencyObject2 != null && !(dependencyObject2 is UIElement))
				{
					dependencyObject2 = VisualTreeHelper.GetParent(dependencyObject2);
				}
				if (dependencyObject2 is UIElement uIElement)
				{
					uIElement.InvalidateMeasure();
					uIElement.InvalidateArrange();
					uIElement.InvalidateVisual();
					num++;
				}
			}
			if (num > 0)
			{
				RepaintAllVisuals();
				Log.Warn($"Recovered from render-data corruption by rebuilding {num} visual(s).");
			}
			return num > 0;
		}
		catch (Exception ex)
		{
			Log.Error("Visual repair failed: " + ex.Message);
			return false;
		}
	}

	private static void CollectCorruptVisuals(Visual visual, List<Visual> corruptVisuals)
	{
		try
		{
			VisualTreeHelper.GetDrawing(visual);
		}
		catch (Exception)
		{
			corruptVisuals.Add(visual);
		}
		int childrenCount = VisualTreeHelper.GetChildrenCount(visual);
		for (int i = 0; i < childrenCount; i++)
		{
			if (VisualTreeHelper.GetChild(visual, i) is Visual visual2)
			{
				CollectCorruptVisuals(visual2, corruptVisuals);
			}
		}
	}

	public static void RepaintAllVisuals()
	{
		foreach (Window window in Application.Current.Windows)
		{
			InvalidateRecursive(window);
		}
	}

	private static void InvalidateRecursive(Visual visual)
	{
		(visual as UIElement)?.InvalidateVisual();
		int childrenCount = VisualTreeHelper.GetChildrenCount(visual);
		for (int i = 0; i < childrenCount; i++)
		{
			if (VisualTreeHelper.GetChild(visual, i) is Visual visual2)
			{
				InvalidateRecursive(visual2);
			}
		}
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/app.xaml", UriKind.Relative);
			Application.LoadComponent(this, resourceLocator);
		}
	}

	[STAThread]
	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public static void Main()
	{
		App app = new App();
		app.InitializeComponent();
		app.Run();
	}
}
