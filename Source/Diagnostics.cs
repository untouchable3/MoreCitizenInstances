using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using ColossalFramework;
using ICSharpCode.SharpZipLib.Zip;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal static class Diagnostics
    {
        private const int EventLimit = 200;
        internal const int LogLimit = 512 * 1024;
        private static readonly Queue<string> events = new Queue<string>();
        private static int busy;
        private static int probeSequence;
        private static volatile string lastProbe;
        private static volatile string status = String.Empty;

        internal static bool IsBusy { get { return Interlocked.CompareExchange(ref busy, 0, 0) != 0; } }
        internal static string Status { get { return status; } }
        internal static string LastProbe { get { return lastProbe ?? String.Empty; } }
        internal static int ProbeSequence { get { return Interlocked.CompareExchange(ref probeSequence, 0, 0); } }

        internal static void RefreshLanguage()
        {
            lastProbe = null;
            if (!IsBusy) status = String.Empty;
        }

        internal static void RecordProbe(string result)
        {
            Record(result);
            lastProbe = result;
            Interlocked.Increment(ref probeSequence);
        }

        internal static void Record(string message)
        {
            if (String.IsNullOrEmpty(message)) return;
            if (message.Length > 4096) message = message.Substring(0, 4096);
            lock (events)
            {
                if (events.Count == EventLimit) events.Dequeue();
                events.Enqueue(DateTime.UtcNow.ToString("u") + "  " + message);
            }
        }

        internal static string EventSnapshot()
        {
            lock (events) return events.Count == 0 ? "本次运行尚无 MCI 事件。" : String.Join("\r\n", events.ToArray());
        }

        private static string DirectoryPath()
        {
            string root = Application.persistentDataPath;
            if (String.IsNullOrEmpty(root)) throw new IOException(ModLanguage.Text("找不到游戏数据目录。", "The game data folder could not be found."));
            return Path.Combine(root, "MoreCitizenInstances/Diagnostics");
        }

        internal static void OpenFolder()
        {
            try
            {
                string path = DirectoryPath();
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { status = ModLanguage.Text("打开诊断目录失败 · ", "Could not open the diagnostics folder · ") + ex.Message; }
        }

        internal static void Begin(LatestSaveAttachment save)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            try
            {
                status = ModLanguage.Text("正在导出诊断包…", "Exporting diagnostics…");
                string folder = DirectoryPath();
                string log = Path.Combine(Application.dataPath, "output_log.txt");
                if (!File.Exists(log)) log = Path.Combine(Application.persistentDataPath, "Player.log");
                PedestrianSession city = ProbeLoading.Pedestrians;
                int low = city == null ? 0 : Singleton<CitizenManager>.instance.m_instanceCount;
                int high = city == null ? 0 : city.High.Count;
                string summary = "More Citizen Instances " + typeof(Mod).Assembly.GetName().Version
                    + "\nUTC: " + DateTime.UtcNow.ToString("u") + "\nGame: " + BuildConfig.applicationVersionFull
                    + "\nGame MVID: " + typeof(CitizenManager).Assembly.ManifestModule.ModuleVersionId
                    + "\nMCI MVID: " + typeof(Mod).Assembly.ManifestModule.ModuleVersionId
                    + "\nCity loaded: " + (city != null)
                    + "\nNative citizen instances: " + (city == null ? "n/a" : low.ToString(CultureInfo.InvariantCulture))
                    + (city == null ? "" : "\nNative instance reserve target: " + city.Reserve.Target
                        + "\nNative instance lowest sampled free slots (-1 = unsampled): " + city.Reserve.LowestFree
                        + "\nValidated walking transfers to high pool: " + city.Reserve.Diverted
                        + "\nNative handoff retries blocked by unavailable capacity: " + city.Reserve.BlockedHandoffs
                        + "\nNative handoffs completed / expired: " + city.Reserve.CompletedHandoffs + " / " + city.Reserve.ExpiredHandoffs
                        + "\nLongest native handoff wait in frames: " + city.Reserve.LongestWait
                        + "\nNative traffic sample waiting / riding / TM:PE parking: " + city.Traffic.Waiting
                        + " / " + city.Traffic.Riding + " / " + city.Traffic.Parking)
                    + "\nHigh pedestrian count: " + (city == null ? "n/a" : high.ToString(CultureInfo.InvariantCulture))
                    + "\nCombined citizen instances: " + (city == null ? "n/a" : (low + high).ToString(CultureInfo.InvariantCulture))
                    + "\nHigh pedestrian hooks active: " + OverflowHooks.Ready
                    + "\nNative walking suffix handoff active: " + NativePedestrianHandoff.Active
                    + "\nTM:PE stuck entity recovery active: " + TmpeRecoveryCompatibility.Active
                    + "\nTM:PE resident panel high instance removal active: " + TmpeRecoveryCompatibility.PanelActive
                    + "\nLSM Revisited recovery active: " + OverflowHooks.LoadRecoveryActive
                    + "\nMovable Bridge crossing adapter active: " + CitizenSignals.BridgeActive
                    + "\nNode Controller Renewal crossing gap adapter active: " + NodeControllerPedestrians.Active
                    + "\nAdaptive Roads transition obstacle adapter active: " + AdaptiveRoadObstacles.Active
                    + "\nAdaptive Roads lane prop rules active: " + (AdaptiveRoadObstacles.LaneRules != null)
                    + "\nWatch It count adapter active: " + OverflowHooks.WatchItActive
                    + "\nWatch It native counting registered: " + (OverflowHooks.WatchItNativeProvider != null)
                    + "\nTM:PE crossings / arrival: " + TmpePedestrians.CrossingsActive + " / " + TmpePedestrians.ArrivalActive
                    + "\nTMCE / MCU: " + PopulationCompatibility.TmceActive + " / " + PopulationCompatibility.McuActive
                    + "\nFPS Camera / Broken Nodes Detector: " + CameraCompatibility.FpsActive + " / " + CameraCompatibility.BrokenNodesActive
                    + "\nResident panel selection: " + ResidentSelection.Active
                    + "\n事件文件保留本次运行最近 200 条 MCI 事件，日志摘录最多 512 KiB。";
                string mods = CompatibilitySnapshot.Capture().Report() + "\n" + RuntimePatchReport.Capture();
                string recent = EventSnapshot();
                if (!ThreadPool.QueueUserWorkItem(delegate(object unused)
                {
                    try
                    {
                        string attachment;
                        string path = WriteBundle(folder, summary, mods, recent, log, save, out attachment);
                        status = ModLanguage.Text("已导出 · ", "Exported · ") + path + (attachment.Length == 0 ? "" : "\n" + attachment);
                    }
                    catch (Exception ex) { status = ModLanguage.Text("导出失败 · ", "Export failed · ") + ex.Message; }
                    finally { Interlocked.Exchange(ref busy, 0); }
                })) throw new IOException(ModLanguage.Text("后台写入任务未启动。", "The background export could not start."));
            }
            catch (Exception ex)
            {
                status = ModLanguage.Text("导出失败 · ", "Export failed · ") + ex.Message;
                Interlocked.Exchange(ref busy, 0);
            }
        }

        internal static string WriteBundle(string directory, string summary, string mods, string recent, string log,
            LatestSaveAttachment save, out string attachment)
        {
            Directory.CreateDirectory(directory);
            string file = "MCI-diagnostics-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N") + ".zip";
            string final = Path.Combine(directory, file);
            string pending = final + ".partial";
            attachment = "";
            try
            {
                using (FileStream stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    string tail = ReadLog(log);
                    bool attached = false;
                    if (save != null)
                    {
                        string reason = save.UnavailableReason;
                        if (reason == null)
                        {
                            attachment = ModLanguage.Text("已附上存档 · ", "Save attached · ") + save.Preview;
                            try
                            {
                                WriteArchive(stream, summary + "\n" + attachment, mods, recent, tail, save);
                                attached = true;
                            }
                            catch (IOException ex) { reason = ex.Message; }
                            catch (UnauthorizedAccessException ex) { reason = ex.Message; }
                            catch (ICSharpCode.SharpZipLib.SharpZipBaseException ex) { reason = ex.Message; }
                        }
                        if (!attached)
                        {
                            attachment = ModLanguage.Text("本次未附上存档 · ", "No save attached · ") + reason;
                            summary += "\n" + attachment;
                            // An interrupted save entry may already have written bytes to the ZIP.
                            stream.SetLength(0);
                            stream.Position = 0;
                        }
                    }
                    if (!attached) WriteArchive(stream, summary, mods, recent, tail, null);
                }
                File.Move(pending, final);
                return final;
            }
            finally
            {
                if (File.Exists(pending)) File.Delete(pending);
            }
        }

        private static void WriteArchive(Stream stream, string summary, string mods, string recent, string tail,
            LatestSaveAttachment save)
        {
            using (var zip = new ZipOutputStream(stream))
            {
                zip.IsStreamOwner = false;
                if (save != null) save.WriteTo(zip);
                WriteText(zip, "summary.txt", summary);
                WriteText(zip, "compatibility.txt", mods);
                WriteText(zip, "mci-events.txt", recent);
                WriteText(zip, "game-log-tail.txt", tail);
                zip.Finish();
            }
        }

        private static string ReadLog(string path)
        {
            try
            {
                using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long end = file.Length;
                    int count = (int)Math.Min(LogLimit, end);
                    file.Position = end - count;
                    byte[] data = new byte[count];
                    int total = 0;
                    while (total < count)
                    {
                        int n = file.Read(data, total, count - total);
                        if (n == 0) break;
                        total += n;
                    }
                    string content = Encoding.UTF8.GetString(data, 0, total);
                    return end > count ? "[截取日志末尾，首行可能不完整]\r\n" + content : content;
                }
            }
            catch (IOException ex) { return "无法读取游戏日志 · " + ex.Message; }
            catch (UnauthorizedAccessException ex) { return "无法读取游戏日志 · " + ex.Message; }
        }

        private static void WriteText(ZipOutputStream zip, string name, string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            // Legacy Unity may lack CP437. Select UTF-8 per entry so other mods keep their ZIP settings.
            zip.PutNextEntry(new ZipEntry(name) { IsUnicodeText = true });
            zip.Write(data, 0, data.Length);
            zip.CloseEntry();
        }
    }
}
