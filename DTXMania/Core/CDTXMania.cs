using System.Diagnostics;
using System.Globalization;
using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Runtime;
using System.Text;
using DTXMania.Core.Audio;
using DTXMania.Core.Framework;
using DTXMania.Core.OpenGL;
using DTXMania.SongDb;
using DTXMania.UI;
using FDK;
using Hexa.NET.ImGui;
using ResourceManager = DTXMania.UI.ResourceManager;
using DTXMania.UI.Drawable;
using DTXMania.UI.Inspector;
using DTXMania.UI.Skin;
using DTXMania.UI.Text;
using Hexa.NET.GLFW;

namespace DTXMania.Core;

internal partial class CDTXMania
{
    //these get set when initializing the game
    public static string VERSION_DISPLAY; // = "DTX:NX:A:A:2024051900";
    public static string VERSION; // = "v1.4.2 20240519";

    public static readonly UI.DynamicElements.GameInfo gameInfo = new();
    public static readonly UI.DynamicElements.PlayingSong playingSong = new();

    public DTXManiaGL maniaGl;
    
    public static CDTXMania app { get; private set; }

    public static CCharacterConsole actDisplayString // act文字コンソール
    {
        get;
        private set;
    }

    public static bool bCompactMode { get; private set; }
    public static CConfigIni ConfigIni { get; set; }

    /// <summary>
    /// The shared Rich Presence integration instance, or <see langword="null"/> if it is disabled.
    /// </summary>
    public static CDiscordRichPresence? DiscordRichPresence { get; set; }

    //current language
    public static bool isJapanese { get; private set; }

    public static void SetLanguage(bool jp)
    {
        isJapanese = jp;
    }

    public static void ApplyLanguageMode(CConfigIni.LanguageMode mode)
    {
        bool jp = mode switch
        {
            CConfigIni.LanguageMode.Japanese => true,
            CConfigIni.LanguageMode.English => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja",
        };
        SetLanguage(jp);
    }

    public static CDTX DTX
    {
        get => dtx;
        set
        {
            if ((dtx != null) && (app != null))
            {
                dtx.OnDeactivate();
            }

            dtx = value;
        }
    }

    public static CFPS FPS { get; private set; }
    public static CInputManager InputManager { get; private set; }
    public static int nSongDifficulty { get; set; }

    /// <summary>
    /// The <see cref="STHitRanges"/> for all drum chips, except pedals, composed from the confirmed <see cref="CSongListNode"/> and <see cref="CConfigIni"/> settings.
    /// </summary>
    public static STHitRanges stDrumHitRanges
    {
        get
        {
            SongNode parentNode = chosenSong?.parent;
            if (parentNode?.nodeType == SongNode.ENodeType.BOX)
                return STHitRanges.tCompose(parentNode.stDrumHitRanges, ConfigIni.stDrumHitRanges);

            return ConfigIni.stDrumHitRanges;
        }
    }

    /// <summary>
    /// The <see cref="STHitRanges"/> for all drum pedal chips, composed from the confirmed <see cref="CSongListNode"/> and <see cref="CConfigIni"/> settings.
    /// </summary>
    public static STHitRanges stDrumPedalHitRanges
    {
        get
        {
            SongNode parentNode = chosenSong?.parent;
            if (parentNode?.nodeType == SongNode.ENodeType.BOX)
                return STHitRanges.tCompose(parentNode.stDrumPedalHitRanges, ConfigIni.stDrumPedalHitRanges);

            return ConfigIni.stDrumPedalHitRanges;
        }
    }

    /// <summary>
    /// The <see cref="STHitRanges"/> for guitar chips, composed from the confirmed <see cref="CSongListNode"/> and <see cref="CConfigIni"/> settings.
    /// </summary>
    public static STHitRanges stGuitarHitRanges
    {
        get
        {
            SongNode parentNode = chosenSong?.parent;
            if (parentNode?.nodeType == SongNode.ENodeType.BOX)
                return STHitRanges.tCompose(parentNode.stGuitarHitRanges, ConfigIni.stGuitarHitRanges);

            return ConfigIni.stGuitarHitRanges;
        }
    }

    /// <summary>
    /// The <see cref="STHitRanges"/> for bass guitar chips, composed from the confirmed <see cref="CSongListNode"/> and <see cref="CConfigIni"/> settings.
    /// </summary>
    public static STHitRanges stBassHitRanges
    {
        get
        {
            SongNode parentNode = chosenSong?.parent;
            if (parentNode?.nodeType == SongNode.ENodeType.BOX)
                return STHitRanges.tCompose(parentNode.stBassHitRanges, ConfigIni.stBassHitRanges);

            return ConfigIni.stBassHitRanges;
        }
    }

    public static STHitRanges HitRangesFor(EPlayer player, EChartPart part)
    {
        if (player == EPlayer.Drums)
        {
            return stDrumHitRanges;
        }

        STHitRanges windows = player == EPlayer.Guitar1 ? ConfigIni.stGuitarHitRanges : ConfigIni.stBassHitRanges;

        SongNode parentNode = chosenSong?.parent;
        if (parentNode?.nodeType != SongNode.ENodeType.BOX)
        {
            return windows;
        }

        return STHitRanges.tCompose(part == EChartPart.Guitar ? parentNode.stGuitarHitRanges : parentNode.stBassHitRanges, windows);
    }

    public static CPad Pad { get; private set; }

    public static Input Input { get; private set; }
    public static Random Random { get; private set; }
    public static CSkin Skin { get; private set; }
    
    public static CStagePerfGuitarScreen stagePerfGuitarScreen => StageManager.stagePerfGuitarScreen;
    public static CStagePerfDrumsScreen stagePerfDrumsScreen => StageManager.stagePerfDrumsScreen;
    public static CStagePerfCommonScreen stagePerfScreen => StageManager.stagePerfScreen;
    
    public static StageManager StageManager { get; private set; }
    public static SkinManager SkinManager { get; private set; }

    public static ResourceManager Resources { get; private set; }

    //null in compact mode
    public static SongDb.SongDb? SongDb { get; private set; }

    public static string executableDirectory { get; private set; }
    public static string strCompactModeFile { get; private set; }

    //a chart path as the first argument plays only that chart, then exits
    public static void ReadCommandLine()
    {
        string[] args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && !args[1].StartsWith('-') && File.Exists(args[1]))
        {
            bCompactMode = true;
            strCompactModeFile = Path.GetFullPath(args[1]);
        }
    }

    //stands in for what song select would have picked
    public static void SelectCompactModeChart()
    {
        CChartData chart = new();
        chart.FileInformation.AbsoluteFilePath = strCompactModeFile;
        chart.FileInformation.AbsoluteFolderPath = Path.GetDirectoryName(strCompactModeFile) + Path.DirectorySeparatorChar;

        SongNode song = new(null, SongNode.ENodeType.SONG) { title = Path.GetFileNameWithoutExtension(strCompactModeFile) };
        song.charts[0] = chart;
        song.chartCount = 1;

        UpdateSelection(song, chart, 0);
    }
    public static CTimer Timer { get; private set; }
    
    public static GameRenderTarget? GameRenderTarget =>
        (app?.maniaGl?.host as GlfwOpenGlHost)?.GameRenderTarget;

    public bool bApplicationActive => maniaGl.isFocused;
    
    //fork
    public static STDGBVALUE<List<int>> listAutoGhostLag = new();
    public static STDGBVALUE<List<int>> listTargetGhsotLag = new();

    public static STDGBVALUE<CScoreIni.CPerformanceEntry> listTargetGhostScoreData = new();
    
    //new
    public static UIGroup persistentUIGroup { get; private set; } = new("PersistentUIGroup");
    public static GitaDoraTransition gitadoraTransition { get; private set; }

    //how many songs have we played, gets incremented whenever we transition from StageLoading to StagePerformance
    public static int nStageNumber = 0;
    
    // Constructor
    public CDTXMania(DTXManiaGL dtxManiaGl)
    {
        maniaGl = dtxManiaGl;
        app = this;

        //Update version information
        Assembly assembly = Assembly.GetExecutingAssembly();
        DateTime? buildDate = GetAssemblyBuildDateTime() ?? DateTime.UnixEpoch;
        string appName = "DTXManiaNX";
        VERSION = $"v{assembly.GetName().Version.ToString().Substring(0, 5)} Beta ({buildDate:yyyyMMdd})";
        VERSION_DISPLAY = $"DTX:NX:A:A:{buildDate:yyyyMMdd}00 Beta";

        //global bindings any layout can use: "Game.*" and "Config.*". The providers are read lazily, so
        //it doesn't matter that ConfigIni isn't loaded yet
        gameInfo.Version = VERSION;
        gameInfo.VersionDisplay = VERSION_DISPLAY;
        UI.DynamicElements.UIDataContext.Global.RegisterObject("Game", () => gameInfo);
        UI.DynamicElements.UIDataContext.Global.RegisterObject("Song", () => playingSong);
        UI.DynamicElements.UIDataContext.Global.RegisterTexture("Song.AlbumArt", () => playingSong.AlbumArt);
        UI.DynamicElements.UIDataContext.Global.RegisterObject("Config", () => ConfigIni);

        #region [ Determine strEXE folder ]

        //-----------------
        // BEGIN #23629 2010.11.13 from: デバッグ時は Application.ExecutablePath が ($SolutionDir)/bin/x86/Debug/ などになり System/ の読み込みに失敗するので、カレントディレクトリを採用する。（プロジェクトのプロパティ→デバッグ→作業ディレクトリが有効になる）
#if DEBUG
        executableDirectory = Environment.CurrentDirectory + Path.DirectorySeparatorChar;
#else
        executableDirectory = AppContext.BaseDirectory;
#endif
        // END #23629 2010.11.13 from
        //-----------------

        #endregion

        #region [ Read Config.ini ]

        //---------------------
        ConfigIni = new CConfigIni();
        string path = executableDirectory + "Config.ini";
        if (File.Exists(path))
        {
            try
            {
                ConfigIni.tReadFromFile(path);
            }
            catch
            {
                //ConfigIni = new CConfigIni();	// 存在してなければ新規生成
            }
        }

        // Apply the configured display language (Auto follows the OS UI culture).
        ApplyLanguageMode(ConfigIni.languageMode);

        // 2012.8.22 Config.iniが無いときに初期値が適用されるよう、この設定行をifブロック外に移動

        //---------------------

        #endregion

        #region [ Start output log ]

        //---------------------
        Trace.AutoFlush = true;
        if (ConfigIni.bOutputLogs)
        {
            try
            {
                Trace.Listeners.Add(new CTraceLogListener(new StreamWriter("DTXManiaLog.txt", false, Encoding.Unicode)));
            }
            catch (UnauthorizedAccessException) // #24481 2011.2.20 yyagi
            {
                int c = isJapanese ? 0 : 1;
                string[] mes_writeErr =
                {
                    "DTXManiaLog.txtへの書き込みができませんでした。書き込みできるようにしてから、再度起動してください。",
                    "Failed to write DTXManiaLog.txt. Please set it writable and try again."
                };
                NativeMessageBox.Show("DTXMania boot error", mes_writeErr[c]);
                Environment.Exit(1);
            }
        }
        
        Trace.WriteLine("");
        Trace.WriteLine("DTXMania powered by YAMAHA Silent Session Drums");
        Trace.WriteLine($"Release: {VERSION}");
        Trace.WriteLine("");
        Trace.TraceInformation("----------------------");
        Trace.TraceInformation("■ アプリケーションの初期化");
        Trace.TraceInformation("OS Version: " + Environment.OSVersion);
        Trace.TraceInformation("ProcessorCount: " + Environment.ProcessorCount);
        Trace.TraceInformation("CLR Version: " + Environment.Version);
        //---------------------

        #endregion
        
        strWindowTitle = appName + " " + VERSION;
        
        DTX = null;

        Resources = new ResourceManager();
        
        ConfigIni.SyncGraphicsSettings(maniaGl.host);
        UpdateWindowTitle();
        
        Trace.TraceInformation("Initializing graphics backend");
        Trace.TraceInformation($"Graphics backend: {maniaGl.host.Renderer.name}");
        maniaGl.host.InitializeGraphics();
        
        SetupInitializers();
    }

    // Methods

    #region [ #24609 リザルト画像をpngで保存する ] // #24609 2011.3.14 yyagi; to save result screen in case BestRank or HiSkill.

    /// <summary>
    /// リザルト画像のキャプチャと保存。
    /// </summary>
    /// <param name="strFilename">保存するファイル名(フルパス)</param>
    public bool SaveResultScreen(string strFullPath)
    {
        Trace.TraceInformation($"Saving result screen to {strFullPath}");
        Trace.TraceError("Saving result screen is currently disabled because of moving to OpenGL.");
        return false;
        // string strSavePath = Path.GetDirectoryName(strFullPath);
        // if (!Directory.Exists(strSavePath))
        // {
        //     try
        //     {
        //         Directory.CreateDirectory(strSavePath);
        //     }
        //     catch
        //     {
        //         return false;
        //     }
        // }
        //
        // // http://www.gamedev.net/topic/594369-dx9slimdxati-incorrect-saving-surface-to-file/
        // using (Surface pSurface = app.Device.GetRenderTarget(0))
        // {
        //     Surface.ToFile(pSurface, strFullPath, ImageFileFormat.Png);
        // }
        //
        // return true;
    }

    #endregion

    /// <summary>
    /// How many physical pixels one layout pixel is drawn at. Elements that size themselves in pixels read
    /// this while drawing, so it is the scale of whatever is being drawn right now — the game window, or
    /// whatever <see cref="PushRenderScale"/> is scoped around.
    /// </summary>
    public static float renderScale
    {
        get => renderScaleOverride ?? gameRenderScale;
        set => gameRenderScale = value;
    }

    private static float gameRenderScale = 1.0f;
    private static float? renderScaleOverride;

    /// <summary>Draws a subtree at a different scale than the game window, for the length of the returned
    /// scope. Nests, and cannot outlive the draw it belongs to.</summary>
    public static RenderScaleScope PushRenderScale(float scale) => new(scale);

    public readonly struct RenderScaleScope : IDisposable
    {
        private readonly float? previous;

        internal RenderScaleScope(float scale)
        {
            previous = renderScaleOverride;
            renderScaleOverride = scale;
        }

        public void Dispose() => renderScaleOverride = previous;
    }

    private static readonly ConcurrentQueue<Action> mainThreadActions = new();

    //allows running code on the main thread from other threads
    public static void RunOnMainThread(Action action)
    {
        if (action != null)
        {
            mainThreadActions.Enqueue(action);
        }
    }

    private static void PumpMainThreadActions()
    {
        while (mainThreadActions.TryDequeue(out Action? action))
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Trace.TraceError($"Main-thread action failed: {e}");
            }
        }
    }

    //held so the per-frame output check does not allocate a delegate
    private static readonly Func<AudioDeviceOptions> audioSettings = () => AudioDeviceOptions.FromConfig(ConfigIni);

    //the frame that finishes startup still draws as a startup frame
    private bool startupFrame = true;

    public void Update()
    {
        PumpMainThreadActions();

        startupFrame = !startupFinished;
        if (startupFrame)
        {
            StartupTick();
            StageManager?.UpdateStage();
            return;
        }

        Timer.tUpdate();
        AudioMixer.Timer.tUpdate();

        FrameProfiler.Begin(FrameSection.DeviceScan);
        CStage.EStage stage = StageManager.rCurrentStage.eStageID;


        //don't constantly scan unless we lost a midi device
        if (stage == CStage.EStage.Performance_6)
        {
            if (InputManager.lostMidiDevice)
            {
                InputManager.ScanDevices();
            }
        }
        else
        {
            InputManager.ScanDevices();
        }

        FrameProfiler.End(FrameSection.DeviceScan);

        FrameProfiler.Begin(FrameSection.Sound);
        if (stage != CStage.EStage.Performance_6)
        {
            //reclaims released clips when nothing is playing to do it. During a song chips play
            //constantly and sweep as they go, so there is nothing here for it to find anyway
            AudioMixer.Update();

            //rebuilding the output reloads every sound and the performance timer, so not during a song.
            //Not while config is open either: it applies its own device changes on exit
            if (stage != CStage.EStage.Config_3)
            {
                AudioMixer.FollowSystemOutput(audioSettings);
                OfferAudioConfigOnFailure();
                app.UpdateWindowTitle();
            }
        }
        FrameProfiler.End(FrameSection.Sound);

        bool keyboardTakenByImGui = InspectorManager.inspectorEnabled && ImGui.GetIO().WantCaptureKeyboard;
        InputManager.Keyboard.preventKeyboardInput = keyboardTakenByImGui || UITextInput.IsAnyActive || GameStatus.preventGameKeyboardInput;

        //a field reads the window's own characters, so it is the one thing that does not stop it
        if (keyboardTakenByImGui || GameStatus.preventGameKeyboardInput)
        {
            TextInput.Clear();
        }

        //an inspector window under the pointer takes the click, unless it is the one showing the game
        if (InspectorManager.inspectorEnabled && ImGui.GetIO().WantCaptureMouse && !InspectorManager.PointerIsOverGame)
        {
            PointerInput.ClearEdges();
        }

        //poll input
        FrameProfiler.Begin(FrameSection.InputPolling);
        InputManager.tPolling(bApplicationActive, ConfigIni.bBufferedInput);
        FrameProfiler.End(FrameSection.InputPolling);
        
        //todo: replace
        FPS.tUpdateCounter();
        
        if (bApplicationActive) // DTXMania本体起動中の本体/モニタの省電力モード移行を抑止
            CPowerManagement.tDisableMonitorSuspend();
        
        if (ConfigIni.nSleepNMsEveryFrame >= 0) // #xxxxx 2011.11.27 yyagi
        {
            Thread.Sleep(ConfigIni.nSleepNMsEveryFrame); ///?????
        }
        
        //input is read once, here, by whoever holds focus
        UIFocus.Dispatch();

        //after the dispatch, so what it asks a stage for is not overwritten by the frame's own input
        PerformanceRun.Update();

        MouseCursor.Update(maniaGl);

        //input nobody was listening for is dropped rather than delivered late
        TextInput.Clear();
        PointerInput.ClearEdges();

        FrameProfiler.Begin(FrameSection.StageUpdate);
        StageManager.UpdateStage();
        FrameProfiler.End(FrameSection.StageUpdate);
    }

    public void Draw()
    {
        UICanvas.Place(persistentUIGroup, UiCanvasFit.Fill);

        if (startupFrame)
        {
            StageManager?.DrawStage();
            persistentUIGroup.Draw(Matrix4x4.Identity);
            return;
        }

        FrameProfiler.Begin(FrameSection.StageDraw);

        FrameProfiler.Begin(FrameSection.StageOwnDraw);
        StageManager.DrawStage();
        FrameProfiler.End(FrameSection.StageOwnDraw);

        FrameProfiler.Begin(FrameSection.PersistentUiDraw);
        persistentUIGroup.Draw(Matrix4x4.Identity);
        FrameProfiler.End(FrameSection.PersistentUiDraw);

        FrameProfiler.End(FrameSection.StageDraw);

        StageManager.HandleStageChanges();
    }

    public static void tRunGarbageCollector()
    {
        //LOHに対するコンパクションを要求
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        //通常通り、LOHへのGCを抑制
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.Default;
    }

    public static CScoreIni UpdateBGMAdjustHistoryPlayCountIntScoreIni(string strNewHistoryLine)
    {
        string strFilename = DTX.strFileNameFullPath + ".score.ini";
        CScoreIni ini = new(strFilename);
        if (!File.Exists(strFilename))
        {
            ini.stFile.Title = DTX.TITLE;
            ini.stFile.Name = DTX.strFileName;
            ini.stFile.Hash = CScoreIni.tComputeFileMD5(DTX.strFileNameFullPath);

            // 0: hiscore drums
            // 1: hiskill drums
            // primary = all except pedals, secondary = pedals
            ini.stSection[0].stPrimaryHitRanges = stDrumHitRanges;
            ini.stSection[0].stSecondaryHitRanges = stDrumPedalHitRanges;
            ini.stSection[1].stPrimaryHitRanges = stDrumHitRanges;
            ini.stSection[1].stSecondaryHitRanges = stDrumPedalHitRanges;

            // 2: hiscore guitar
            // 3: hiskill guitar
            // primary = all, secondary = unused (zero out)
            ini.stSection[2].stPrimaryHitRanges = stGuitarHitRanges;
            ini.stSection[2].stSecondaryHitRanges = new STHitRanges();
            ini.stSection[3].stPrimaryHitRanges = stGuitarHitRanges;
            ini.stSection[3].stSecondaryHitRanges = new STHitRanges();

            // 4: hiscore bass guitar
            // 5: hiskill bass guitar
            // primary = all, secondary = unused (zero out)
            ini.stSection[4].stPrimaryHitRanges = stBassHitRanges;
            ini.stSection[4].stSecondaryHitRanges = new STHitRanges();
            ini.stSection[5].stPrimaryHitRanges = stBassHitRanges;
            ini.stSection[5].stSecondaryHitRanges = new STHitRanges();
        }

        ini.stFile.BGMAdjust = DTX.nBGMAdjust;
        STDGBVALUE<bool> isUpdateNeeded = CScoreIni.tGetIsUpdateNeeded();
        if (isUpdateNeeded.Drums || isUpdateNeeded.Guitar || isUpdateNeeded.Bass)
        {
            if (isUpdateNeeded.Drums)
            {
                ini.stFile.PlayCountDrums++;
            }

            if (isUpdateNeeded.Guitar)
            {
                ini.stFile.PlayCountGuitar++;
            }

            if (isUpdateNeeded.Bass)
            {
                ini.stFile.PlayCountBass++;
            }

            ini.tAddHistory(strNewHistoryLine);
            if (!bCompactMode)
            {
                chosenChartData.SongInformation.NbPerformances.Drums =
                    ini.stFile.PlayCountDrums;
                chosenChartData.SongInformation.NbPerformances.Guitar =
                    ini.stFile.PlayCountGuitar;
                chosenChartData.SongInformation.NbPerformances.Bass =
                    ini.stFile.PlayCountBass;
                for (int j = 0; j < ini.stFile.History.Length; j++)
                {
                    chosenChartData.SongInformation.PerformanceHistory[j] =
                        ini.stFile.History[j];
                }
            }
        }

        if (ConfigIni.bScoreIniを出力する)
        {
            ini.tExport(strFilename);
        }

        if (!bCompactMode)
        {
            chosenChartData?.UpdateScoreIniInformation();
            if (chosenSong != null && confirmedSongDifficulty >= 0 && confirmedSongDifficulty < chosenSong.charts.Length)
            {
                chosenSong.charts[confirmedSongDifficulty]?.UpdateScoreIniInformation();
            }
        }

        return ini;
    }
    
    //so the offer comes once per giving up rather than once per frame
    private bool offeredAudioConfig;

    private void OfferAudioConfigOnFailure()
    {
        if (!AudioMixer.OutputGaveUp)
        {
            offeredAudioConfig = false;
            return;
        }

        if (offeredAudioConfig)
        {
            return;
        }

        offeredAudioConfig = true;
        _ = OfferAudioConfig();
    }

    private static async Task OfferAudioConfig()
    {
        string title = isJapanese ? "サウンドデバイスを開けません" : "The audio output could not be opened";

        string description = isJapanese
            ? $"{AudioMixer.OutputError}\n\nCONFIGでサウンドの設定を変更しますか？\n変更しない場合、無音のまま続行します。"
            : $"{AudioMixer.OutputError}\n\nOpen CONFIG to change the audio settings?\n"
              + "The game carries on without sound if you do not.";

        string[] options = isJapanese
            ? ["CONFIGを開く", "無視する"]
            : ["Open CONFIG", "Ignore"];

        //anything but a deliberate yes leaves it alone, including dismissing the dialog
        if (await Modal.ShowAsync(persistentUIGroup, title, description, options) != 0)
        {
            return;
        }

        RunOnMainThread(() => StageManager.tChangeStage(StageManager.stageConfig));
    }

    public void UpdateWindowTitle()
    {
        AudioDeviceStatus audio = AudioMixer.Device.Status;
        AudioLatency latency = AudioMixer.Device.Latency;

        //the whole wait, not the buffer that is only part of it: a driver whose path reaches past its own
        //buffer reports more, and the buffer size is shown beside it rather than in place of it
        string wait = latency.IsKnown ? $" {latency.Ms:0.0}ms" : "";

        string buffer = audio.BufferFrames > 0
            ? $" {audio.BufferFrames} {audio.FrameUnit}"
            : audio.BufferMs < 0
                ? ""
                : $" {audio.BufferLatencyMs:0.0}ms buffer";

        maniaGl.SetWindowTitle($"{strWindowTitle} {audio.Backend}{wait}{buffer}");
    }
    
    public static SongNode chosenSong { get; private set; }
    public static CChartData chosenChartData { get; private set; }
    public static int confirmedSongDifficulty { get; private set; }
    
    public static void UpdateSelection(SongNode song, CChartData chartData, int difficulty)
    {
        chosenSong = song;

        chosenChartData = chartData?.ForCurrentInstrument();
        confirmedSongDifficulty = difficulty;
    }

    #region [ private ]

    //-----------------
    private bool bTerminated;
    private static CDTX dtx;
    private string strWindowTitle = "";

    public void tTerminate() // t終了処理
    {
        if (bTerminated) return;
        
        CPowerManagement.tEnableMonitorSuspend();

        void SafeTerminate(string name, Action action)
        {
            Trace.TraceInformation($"Cleaning up {name}");
            try
            {
                action();
            }
            catch (Exception e)
            {
                Trace.TraceError(e.Message);
            }
        }

        Trace.TraceInformation("Shutting down application");

        SafeTerminate("Persistent UI Group", () =>
        {
            if (persistentUIGroup != null)
            {
                persistentUIGroup.Dispose();
            }
        });
            
        SafeTerminate("Current Stage", () =>
        {
            if (StageManager.rCurrentStage is { bActivated: true })
                StageManager.rCurrentStage.OnDeactivate();
        });
        SafeTerminate("SongDb", () =>
        {
            SongDb = null;
        });
        SafeTerminate("Skin", () =>
        {
            if (Skin != null)
            {
                Skin.tSaveSkinConfig();
                Skin.Dispose();
                Skin = null;
            }
        });
        SafeTerminate("AudioMixer", () => { AudioMixer.Shutdown(); });
        SafeTerminate("Pad", () => { Pad = null; });
        SafeTerminate("InputManager", () => { InputManager.Dispose(); });
        SafeTerminate("ActDisplayString", () => { actDisplayString.OnDeactivate(); });
        SafeTerminate("FPS Counter", () => { FPS = null; });
        SafeTerminate("Timer", () => { Timer?.Dispose(); });
        SafeTerminate("Config.ini (and writing it to disk)", () =>
        {
            string path = executableDirectory + "Config.ini";
                
            ConfigIni.tWrite(path);
            Trace.TraceInformation("保存しました。({0})", path);
        });
        SafeTerminate("ResourceManager", () => { Resources.Dispose(); });
        SafeTerminate("Discord Rich Presence", () => { DiscordRichPresence?.Dispose(); });
        Trace.TraceInformation("Finished shutting down application");
        bTerminated = true;
    }
    
    //https://stackoverflow.com/questions/1600962/displaying-the-build-date
    private static DateTime? GetAssemblyBuildDateTime()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var attr = Attribute.GetCustomAttribute(assembly, typeof(BuildDateTimeAttribute)) as BuildDateTimeAttribute;
        return attr?.Built;
    }

    #region [ Windowイベント処理 ]

    //-----------------

    public void KeyPress(GlfwKey key, GlfwMod mods)
    {
        SlimDX.DirectInput.Key dxKey = Glue.SlimDXGLFWGlue.GLFWKeyToSlimDXKey(key);
        for (int i = 0; i < 0x10; i++)
        {
            var captureCode = (SlimDX.DirectInput.Key)ConfigIni.KeyAssign.System[(int)EKeyConfigPad.Capture][i].Code;

            if ((int)captureCode > 0 && dxKey == captureCode)
            {
                string strFullPath = Path.Combine(executableDirectory, "Capture_img");
                strFullPath = Path.Combine(strFullPath, DateTime.Now.ToString("yyyyMMddHHmmss") + ".png");
                SaveResultScreen(strFullPath);
            }
        }
    }

    #endregion
    #endregion

    public static int GetCurrentInstrument()
    {
        return ConfigIni.bDrumsEnabled ? 0 : (int)ConfigIni.ChartFor(EPlayer.Guitar1);
    }
}