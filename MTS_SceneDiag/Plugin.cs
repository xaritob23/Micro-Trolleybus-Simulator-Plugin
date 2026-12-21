using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;

namespace MTS_SceneDiag
{
    // В Assembly-CSharp игры есть свой класс Path, перекрывающий System.IO.Path
    using Path = System.IO.Path;
    using File = System.IO.File;
    using Directory = System.IO.Directory;

    [BepInPlugin(PluginGuid, "MTS Scene Diagnostics", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.mts.scenediag";
        public const string CurrentVersion = "1.0.0";

        private const int WindowId = 0x4D5344;
        private const float WatchDuration = 5.0f;
        private const float WatchInterval = 0.25f;

        private static readonly string[] PresetLabels =
        {
            "menu", "map_on_wires", "map_off_wires", "map_switch", "custom"
        };

        private string reportsRoot;
        private string lastFolder = "";
        private bool menuOpen;
        private int presetIdx = 1;
        private bool includeFullApi = true;
        private bool includeIlRefs = true;
        private bool includePrefabScan = false;

        private Rect windowRect = new Rect(520, 20, 440, 460);
        private Vector2 statusScroll;
        private GUIStyle wrapStyle;
        private GUIStyle errStyle;
        private string status = "Нажмите F8 для быстрого снимка или выберите метку ниже.";
        private string errorText = "";

        private readonly Queue<Action> actions = new Queue<Action>();

        // Запись поведения штанг в динамике (F9)
        private bool watching;
        private float watchStart;
        private float watchNextSample;
        private string watchFilePath;
        private StringBuilder watchBuf;

        private void Awake()
        {
            reportsRoot = Path.Combine(Paths.PluginPath, "MTS_SceneDiag_Reports");
            try { Directory.CreateDirectory(reportsRoot); } catch (Exception) { }
            Logger.LogInfo("MTS SceneDiag " + CurrentVersion + " загружен (только чтение, F7 меню, F8 дамп, F9 запись штанг).");
            Logger.LogInfo("Папка отчётов: " + reportsRoot);
        }

        private void Post(Action a)
        {
            if (a != null) actions.Enqueue(a);
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F7))
                menuOpen = !menuOpen;

            if (Input.GetKeyDown(KeyCode.F8))
                Post(RunDump);

            if (Input.GetKeyDown(KeyCode.F9))
                Post(TogglePoleWatch);

            int guard = 0;
            while (actions.Count > 0 && guard++ < 8)
            {
                Action a = actions.Dequeue();
                try { a(); errorText = ""; }
                catch (Exception e)
                {
                    errorText = "ОШИБКА: " + e.Message;
                    Logger.LogError(e.ToString());
                }
            }

            if (watching)
            {
                float now = Time.unscaledTime;
                if (now >= watchNextSample)
                {
                    float elapsed = now - watchStart;
                    try { watchBuf.Append(DiagCollector.CapturePoleWatchFrame(elapsed)); }
                    catch (Exception e) { watchBuf.AppendLine("  err: " + e.Message); }
                    watchNextSample = now + WatchInterval;
                    if (elapsed >= WatchDuration)
                        FinishPoleWatch();
                }
            }
        }

        private string CurrentLabel()
        {
            return PresetLabels[Mathf.Clamp(presetIdx, 0, PresetLabels.Length - 1)];
        }

        private void RunDump()
        {
            var opt = new DumpOptions
            {
                Label = CurrentLabel(),
                IncludeFullApi = includeFullApi,
                IncludeIlRefs = includeIlRefs,
                IncludePrefabScan = includePrefabScan
            };
            Logger.LogInfo("Запуск диагностики '" + opt.Label + "'...");
            DumpResult r = DiagCollector.RunFullDump(reportsRoot, opt, msg => Logger.LogWarning(msg));
            lastFolder = r.FolderPath;

            var sb = new StringBuilder();
            sb.AppendLine("Готово! Метка: " + opt.Label);
            sb.AppendLine("Папка: " + r.FolderPath);
            sb.AppendLine("Файлы:");
            foreach (string f in r.Files) sb.AppendLine("  " + f);
            if (r.Errors.Count > 0)
            {
                sb.AppendLine("Предупреждения/ошибки секций:");
                foreach (string e in r.Errors) sb.AppendLine("  " + e);
            }
            status = sb.ToString().TrimEnd();
            Logger.LogInfo(status);
        }

        private void TogglePoleWatch()
        {
            if (watching)
            {
                FinishPoleWatch();
                return;
            }
            Directory.CreateDirectory(reportsRoot);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            watchFilePath = Path.Combine(reportsRoot, stamp + "_08_live_pole_watch.txt");
            watchBuf = new StringBuilder(16 * 1024);
            watchBuf.AppendLine("=== MTS SceneDiag LIVE POLE WATCH ===");
            watchBuf.AppendLine("Start: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            watchBuf.AppendLine("Interval: " + WatchInterval.ToString("F2", CultureInfo.InvariantCulture) + "s, Duration: " + WatchDuration.ToString("F1", CultureInfo.InvariantCulture) + "s");
            watchBuf.AppendLine();
            watchStart = Time.unscaledTime;
            watchNextSample = watchStart;
            watching = true;
            status = "Идёт запись штанг (5 сек)... Поезжайте вперёд или поднимите/опустите штанги. F9 — остановить раньше.";
            Logger.LogInfo(status);
        }

        private void FinishPoleWatch()
        {
            watching = false;
            if (watchBuf == null || string.IsNullOrEmpty(watchFilePath)) return;
            File.WriteAllText(watchFilePath, watchBuf.ToString(), new UTF8Encoding(false));
            long kb = Math.Max(1L, (new FileInfo(watchFilePath).Length + 1023L) / 1024L);
            lastFolder = reportsRoot;
            status = "Запись штанг сохранена (" + kb + " KB):\n" + watchFilePath;
            Logger.LogInfo(status);
            watchBuf = null;
        }

        private void CopyFolderPath()
        {
            string p = !string.IsNullOrEmpty(lastFolder) ? lastFolder : reportsRoot;
            GUIUtility.systemCopyBuffer = p;
            status = "Путь скопирован в буфер:\n" + p;
        }

        private void OpenReportsFolder()
        {
            string p = !string.IsNullOrEmpty(lastFolder) && Directory.Exists(lastFolder) ? lastFolder : reportsRoot;
            try
            {
                Directory.CreateDirectory(p);
                Process.Start(new ProcessStartInfo
                {
                    FileName = p,
                    UseShellExecute = true
                });
                status = "Открыта папка:\n" + p;
            }
            catch (Exception e)
            {
                status = "Не удалось открыть папку (" + e.Message + "). Путь:\n" + p;
            }
        }

        private void EnsureStyles()
        {
            if (wrapStyle != null) return;
            wrapStyle = new GUIStyle(GUI.skin.label);
            wrapStyle.wordWrap = true;
            errStyle = new GUIStyle(wrapStyle);
            errStyle.normal.textColor = new Color(1f, 0.35f, 0.35f);
        }

        private void OnGUI()
        {
            if (!menuOpen) return;
            Matrix4x4 old = GUI.matrix;
            float sc = Mathf.Max(1f, Screen.height / 1080f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(sc, sc, 1f));
            float vw = Screen.width / sc;
            float vh = Screen.height / sc;
            windowRect.width = 440f;
            windowRect.height = Mathf.Min(480f, vh - 40f);
            windowRect.x = Mathf.Clamp(windowRect.x, 0f, Mathf.Max(0f, vw - 120f));
            windowRect.y = Mathf.Clamp(windowRect.y, 0f, Mathf.Max(0f, vh - 40f));
            windowRect = GUI.Window(WindowId, windowRect, DrawWindow, "MTS SceneDiag " + CurrentVersion + " (F7/F8/F9)");
            GUI.matrix = old;
        }

        private void DrawWindow(int id)
        {
            EnsureStyles();

            GUILayout.Label("Метка снимка (попадает в имя папки):");
            presetIdx = GUILayout.SelectionGrid(Mathf.Clamp(presetIdx, 0, PresetLabels.Length - 1), PresetLabels, 3);

            GUILayout.Space(4);
            includeFullApi = GUILayout.Toggle(includeFullApi, "Полный API игры (02b_all_game_api.txt)");
            includeIlRefs = GUILayout.Toggle(includeIlRefs, "IL-ссылки ключевых классов (07_il_refs)");
            includePrefabScan = GUILayout.Toggle(includePrefabScan, "Искать префабы ТС в памяти (медленнее)");

            GUILayout.Space(6);
            if (GUILayout.Button("Сделать полный дамп (F8)")) Post(RunDump);
            if (GUILayout.Button(watching ? "Остановить запись штанг (F9)" : "Записать штанги 5 сек (F9)")) Post(TogglePoleWatch);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Копировать путь")) Post(CopyFolderPath);
            if (GUILayout.Button("Открыть папку")) Post(OpenReportsFolder);
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            float scrollH = Mathf.Max(100f, windowRect.height - 235f);
            statusScroll = GUILayout.BeginScrollView(statusScroll, false, true, GUIStyle.none,
                GUI.skin.verticalScrollbar, GUILayout.Height(scrollH));
            if (!string.IsNullOrEmpty(errorText)) GUILayout.Label(errorText, errStyle);
            if (!string.IsNullOrEmpty(status)) GUILayout.Label(status, wrapStyle);
            GUILayout.EndScrollView();

            if (GUILayout.Button("Закрыть (F7)")) menuOpen = false;
            GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }
    }
}
