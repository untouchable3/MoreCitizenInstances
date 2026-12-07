using System;
using System.Collections;
using System.Collections.Generic;
using ColossalFramework.UI;
using ICities;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal sealed class SettingsPage
    {
        private readonly UIComponent root;
        private readonly Action selfTest, liveProbe;
        private UITabstrip tabs;
        private UITabContainer pages;
        private UIButton diagnosticsTab, compatibilityTab;
        private readonly UIPanel[] bodies = new UIPanel[2];
        private bool showOtherMods;
        private LatestSaveAttachment selectedSave;

        private SettingsPage(UIComponent root, Action selfTest, Action liveProbe)
        {
            this.root = root;
            this.selfTest = selfTest;
            this.liveProbe = liveProbe;
        }

        internal static void Add(UIHelperBase helper, Action selfTest, Action liveProbe)
        {
            UIHelper group = helper.AddGroup(new Mod().Name) as UIHelper;
            if (group == null || !(group.self is UIComponent)) return;
            new SettingsPage((UIComponent)group.self, selfTest, liveProbe).Build();
        }

        private void Build()
        {
            ModLanguage.Load();
            new UIHelper(root).AddDropdown("语言 / Language", new[] { "简体中文", "English" },
                ModLanguage.Selected, OnLanguageChanged);
            float width = root.width > 100 ? root.width - 8 : 560;
            tabs = root.AddUIComponent<UITabstrip>();
            tabs.size = new Vector2(width, 38);
            tabs.closeOnReclick = false;
            pages = root.AddUIComponent<UITabContainer>();
            pages.size = new Vector2(width, 320);
            tabs.tabPages = pages;
            diagnosticsTab = AddTab("Diagnostics");
            compatibilityTab = AddTab("Compatibility");
            UpdateTabTitles();
            tabs.selectedIndex = 0;
            tabs.eventSelectedIndexChanged += delegate { Show(); };
            root.eventVisibilityChanged += delegate(UIComponent source, bool visible)
            {
                if (visible && source == root) Show();
            };
            Show();
        }

        private void OnLanguageChanged(int selected)
        {
            if (!ModLanguage.Select(selected)) return;
            UpdateTabTitles();
            Diagnostics.RefreshLanguage();
            PedestrianTool.RefreshLanguage();
            Show();
        }

        private void UpdateTabTitles()
        {
            diagnosticsTab.text = ModLanguage.Text("故障排查", "Diagnostics");
            compatibilityTab.text = ModLanguage.Text("兼容列表", "Compatibility");
        }

        private UIButton AddTab(string title)
        {
            UIButton tab = tabs.AddTab(title);
            tab.text = title;
            tab.autoSize = false;
            tab.size = new Vector2(Mathf.Min(200f, tabs.width / 2f), tabs.height);
            tab.normalBgSprite = "SubBarButtonBase";
            tab.hoveredBgSprite = "SubBarButtonBaseHovered";
            tab.focusedBgSprite = "SubBarButtonBaseFocused";
            tab.pressedBgSprite = "SubBarButtonBasePressed";
            return tab;
        }

        private void Show()
        {
            int index = tabs.selectedIndex;
            if (index < 0 || index >= bodies.Length) return;
            UIPanel parent = (UIPanel)pages.components[index];
            UIPanel old = bodies[index];
            if (old != null)
            {
                old.Hide();
                parent.RemoveUIComponent(old);
                UnityEngine.Object.Destroy(old.gameObject);
            }
            UIPanel body = parent.AddUIComponent<UIPanel>();
            bodies[index] = body;
            body.width = pages.width - 8;
            body.relativePosition = Vector3.zero;
            body.autoLayoutDirection = LayoutDirection.Vertical;
            body.autoLayoutPadding = new RectOffset(0, 4, 2, 4);
            body.autoLayout = true;
            body.autoFitChildrenVertically = true;
            body.eventSizeChanged += delegate(UIComponent sender, Vector2 size)
            {
                if (sender == bodies[index] && tabs.selectedIndex == index)
                    pages.height = Mathf.Max(80, size.y + 12);
            };
            if (index == 0) DiagnosticsPage(body);
            else CompatibilityPage(body);
            pages.height = Mathf.Max(80, body.height + 12);
        }

        private static UILabel Label(UIComponent parent, string value)
        {
            UILabel label = parent.AddUIComponent<UILabel>();
            label.autoSize = false;
            label.width = Mathf.Max(100, parent.width - 10);
            label.autoHeight = true;
            label.wordWrap = true;
            label.textScale = 0.9f;
            label.text = value;
            return label;
        }

        private void DiagnosticsPage(UIPanel body)
        {
            UIHelper controls = new UIHelper(body);
            UILabel result = Label(body, "");
            SetFeedback(result, ProbeLoading.LoadedCity == null ? "" : Diagnostics.LastProbe);
            controls.AddButton(ModLanguage.Text("打开行人测试工具", "Open Pedestrian Test Tool"), delegate
            {
                if (ProbeLoading.LoadedCity == null) SetFeedback(result, ModLanguage.Text("请先加载一座城市。", "Load a city first."));
                else PedestrianTool.Open();
            });
            controls.AddButton(ModLanguage.Text("运行双池自检", "Run Dual-Pool Self-Test"), delegate
            {
                selfTest();
                SetFeedback(result, Diagnostics.LastProbe);
            });
            controls.AddButton(ModLanguage.Text("检查当前城市的实例网格", "Check City Instance Grid"), delegate
            {
                if (ProbeLoading.LoadedCity == null)
                {
                    SetFeedback(result, ModLanguage.Text("请先加载一座城市。", "Load a city first."));
                    return;
                }
                int previous = Diagnostics.ProbeSequence;
                liveProbe();
                result.StartCoroutine(WaitForProbe(result, previous));
            });
            UILabel status = Label(body, "");
            SetFeedback(status, Diagnostics.Status);
            UILabel preview = null;
            controls.AddCheckbox(ModLanguage.Text("包含最近一次的存档", "Include Latest Save"), selectedSave != null, delegate(bool value)
            {
                selectedSave = value ? LatestSaveAttachment.Capture() : null;
                if (preview != null) ShowSavePreview(preview);
            });
            preview = Label(body, "");
            ShowSavePreview(preview);
            UIButton export = null;
            export = (UIButton)controls.AddButton(ModLanguage.Text("导出诊断包", "Export Diagnostic Bundle"), delegate
            {
                Diagnostics.Begin(selectedSave);
                export.StartCoroutine(WaitForExport(export, status));
            });
            if (Diagnostics.IsBusy) export.StartCoroutine(WaitForExport(export, status));
            controls.AddButton(ModLanguage.Text("打开诊断目录", "Open Diagnostics Folder"), delegate
            {
                Diagnostics.OpenFolder();
                SetFeedback(status, Diagnostics.Status);
            });
        }

        private static void SetFeedback(UILabel label, string text)
        {
            label.text = text;
            label.isVisible = !String.IsNullOrEmpty(text);
        }

        private void ShowSavePreview(UILabel preview)
        {
            preview.text = selectedSave == null ? "" : selectedSave.Preview;
            preview.isVisible = selectedSave != null;
        }

        private static IEnumerator WaitForProbe(UILabel label, int previous)
        {
            SetFeedback(label, ModLanguage.Text("已提交网格检查，正在等待模拟线程。", "Grid check queued. Waiting for the simulation thread."));
            float started = Time.realtimeSinceStartup;
            while (label != null && Diagnostics.ProbeSequence == previous && Time.realtimeSinceStartup - started < 15f)
                yield return null;
            if (label != null)
                SetFeedback(label, Diagnostics.ProbeSequence == previous
                    ? ModLanguage.Text("仍在等待网格检查结果，可在诊断包中查看。", "Grid check is still pending. Results will be available in the diagnostic bundle.")
                    : Diagnostics.LastProbe);
        }

        private static IEnumerator WaitForExport(UIButton export, UILabel status)
        {
            export.isEnabled = false;
            SetFeedback(status, Diagnostics.Status);
            while (Diagnostics.IsBusy) yield return null;
            if (export != null) export.isEnabled = true;
            if (status != null) SetFeedback(status, Diagnostics.Status);
        }

        private void CompatibilityPage(UIPanel body)
        {
            CompatibilitySnapshot snapshot = CompatibilitySnapshot.Capture();
            if (snapshot.Errors.Length != 0) Label(body, ModLanguage.Text("部分模组信息读取失败", "Some mod information could not be read."));
            TableRow(body, ModLanguage.Text("模组", "Mod"), ModLanguage.Text("版本", "Version"), ModLanguage.Text("状态", "Status"), ModLanguage.Text("适配功能", "Integration"), true);
            var missing = new List<CompatibilityEntry>();
            foreach (CompatibilityEntry entry in CompatibilitySnapshot.Catalog)
            {
                IList<CompatibilityAssembly> builds = snapshot.Builds(entry.Name);
                if (builds.Count == 0) missing.Add(entry);
                foreach (CompatibilityAssembly item in builds)
                {
                    TableRow(body, entry.Title, item.Version, item.State, AdapterFeature(entry.Name, item, builds.Count), false);
                }
            }
            foreach (CompatibilityEntry entry in missing)
                TableRow(body, entry.Title, "—", ModLanguage.Text("未检测到", "Not found"), "—", false);
            CompatibilityAssembly[] others = snapshot.OtherAssemblies();
            if (others.Length == 0) return;
            string title = ModLanguage.Text("其他程序集（", "Other assemblies (") + others.Length + ModLanguage.Text("）", ")");
            UILabel group = Label(body, "");
            group.isInteractive = true;
            group.padding = new RectOffset(5, 0, 8, 4);
            UIPanel list = body.AddUIComponent<UIPanel>();
            list.width = body.width;
            list.autoLayoutDirection = LayoutDirection.Vertical;
            list.autoLayout = true;
            list.autoFitChildrenVertically = true;
            Action displayGroup = delegate
            {
                group.text = (showOtherMods ? "▾ " : "▸ ") + title;
                list.isVisible = showOtherMods;
                if (!showOtherMods || list.childCount != 0) return;
                TableRow(list, ModLanguage.Text("程序集", "Assembly"), ModLanguage.Text("版本", "Version"), ModLanguage.Text("状态", "Status"), ModLanguage.Text("适配功能", "Integration"), true);
                foreach (CompatibilityAssembly item in others)
                    TableRow(list, item.Name, item.Version, item.State, "—", false);
            };
            group.eventClicked += delegate { showOtherMods = !showOtherMods; displayGroup(); };
            displayGroup();
        }

        private static string AdapterFeature(string name, CompatibilityAssembly item, int buildCount)
        {
            string feature;
            bool active;
            switch (name)
            {
                case "TrafficManager":
                    feature = TmpeRecoveryCompatibility.Active ? ModLanguage.Text("通行与恢复", "Crossing / reset")
                        : TmpePedestrians.CrossingsActive && TmpePedestrians.ArrivalActive ? ModLanguage.Text("过街及抵达", "Crossing / arrival")
                        : TmpePedestrians.CrossingsActive ? ModLanguage.Text("过街规则", "Crossings") : ModLanguage.Text("抵达同步", "Arrival sync");
                    if (TmpeRecoveryCompatibility.PanelActive) feature += ModLanguage.Text("、移除", " / remove");
                    active = TmpeRecoveryCompatibility.Active || TmpePedestrians.CrossingsActive || TmpePedestrians.ArrivalActive; break;
                case "TransferManagerCE": feature = ModLanguage.Text("统计与定位", "Count / locate"); active = PopulationCompatibility.TmceActive; break;
                case "MoreCitizenUnits": feature = ModLanguage.Text("读档保留", "Save recovery"); active = PopulationCompatibility.McuActive; break;
                case "FPSCamera": feature = ModLanguage.Text("行人跟随", "Follow"); active = CameraCompatibility.FpsActive; break;
                case "BrokenNodeDetector": feature = ModLanguage.Text("寻路诊断", "Path diagnostics"); active = CameraCompatibility.BrokenNodesActive; break;
                case "WatchIt":
                    if (item.Enabled != false && OverflowHooks.WatchItNativeProvider != null &&
                        OverflowHooks.WatchItNativeProvider.ManifestModule.ModuleVersionId == item.Build)
                        return ModLanguage.Text("原生计数", "Native count");
                    feature = ModLanguage.Text("实例计数", "Instance count"); active = OverflowHooks.WatchItActive; break;
                case "LoadingScreenModRevisited": feature = ModLanguage.Text("行人清理", "Cleanup"); active = OverflowHooks.LoadRecoveryActive; break;
                case "MovableBridge": feature = ModLanguage.Text("桥梁通行", "Bridge crossing"); active = CitizenSignals.BridgeActive; break;
                case "NodeControllerRenewal": feature = ModLanguage.Text("过街距离", "Crossing gap"); active = NodeControllerPedestrians.Active; break;
                case AdaptiveRoadObstacles.AssemblyName: feature = AdaptiveRoadObstacles.LaneRules != null ? ModLanguage.Text("节点与车道道具", "Node / lane props") : ModLanguage.Text("节点道具", "Node props");
                    active = AdaptiveRoadObstacles.Active; break;
                default: return "—";
            }
            if (!active || item.Enabled == false) return ModLanguage.Text("未启用", "Inactive");
            // Hook status is per assembly name. Multiple builds cannot be distinguished here.
            return buildCount == 1 ? feature : ModLanguage.Text("待确认", "Unconfirmed");
        }

        private static readonly Color32 RowColor = new Color32(115, 125, 138, 255);

        private static void TableRow(UIPanel parent, string name, string version, string state, string feature, bool header)
        {
            UIPanel row = parent.AddUIComponent<UIPanel>();
            float width = parent.width - 10;
            row.size = new Vector2(width, header ? 28 : 33);
            if (!header)
            {
                row.backgroundSprite = "ListItemHover";
                row.color = RowColor;
            }
            Cell(row, name, 0, width * 0.42f);
            Cell(row, version, width * 0.42f, width * 0.19f);
            Cell(row, state, width * 0.61f, width * 0.15f);
            Cell(row, feature, width * 0.76f, width * 0.24f);
        }

        private static void Cell(UIPanel row, string text, float x, float width)
        {
            UILabel cell = row.AddUIComponent<UILabel>();
            cell.isInteractive = false;
            cell.autoSize = false;
            cell.size = new Vector2(width - 6, row.height);
            cell.relativePosition = new Vector3(x + 5, 0);
            cell.verticalAlignment = UIVerticalAlignment.Middle;
            cell.textScale = 0.86f;
            cell.text = text;
            cell.tooltip = text;
        }
    }
}
