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
            float width = root.width > 100 ? root.width - 8 : 560;
            tabs = root.AddUIComponent<UITabstrip>();
            tabs.size = new Vector2(width, 38);
            tabs.closeOnReclick = false;
            pages = root.AddUIComponent<UITabContainer>();
            pages.size = new Vector2(width, 320);
            tabs.tabPages = pages;
            AddTab("故障排查");
            AddTab("兼容列表");
            tabs.selectedIndex = 0;
            tabs.eventSelectedIndexChanged += delegate { Show(); };
            root.eventVisibilityChanged += delegate(UIComponent source, bool visible)
            {
                if (visible && source == root) Show();
            };
            Show();
        }

        private void AddTab(string title)
        {
            UIButton tab = tabs.AddTab(title);
            tab.text = title;
            tab.autoSize = false;
            tab.size = new Vector2(Mathf.Min(200f, tabs.width / 2f), tabs.height);
            tab.normalBgSprite = "SubBarButtonBase";
            tab.hoveredBgSprite = "SubBarButtonBaseHovered";
            tab.focusedBgSprite = "SubBarButtonBaseFocused";
            tab.pressedBgSprite = "SubBarButtonBasePressed";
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
            UILabel result = Label(body, ProbeLoading.LoadedCity == null ? "加载城市后可以操作地图上的行人。" : Diagnostics.LastProbe);
            controls.AddButton("打开行人测试工具", delegate
            {
                if (ProbeLoading.LoadedCity == null) result.text = "请先加载一座城市。";
                else PedestrianTool.Open();
            });
            controls.AddButton("运行双池自检", delegate
            {
                selfTest();
                result.text = Diagnostics.LastProbe;
            });
            controls.AddButton("检查当前城市的实例网格", delegate
            {
                if (ProbeLoading.LoadedCity == null) { result.text = "请先加载一座城市。"; return; }
                int previous = Diagnostics.ProbeSequence;
                liveProbe();
                result.StartCoroutine(WaitForProbe(result, previous));
            });
            UILabel status = Label(body, "");
            ShowDiagnosticStatus(status);
            UILabel preview = null;
            controls.AddCheckbox("包含最近一次的存档", selectedSave != null, delegate(bool value)
            {
                selectedSave = value ? LatestSaveAttachment.Capture() : null;
                if (preview != null) ShowSavePreview(preview);
            });
            preview = Label(body, "");
            ShowSavePreview(preview);
            UIButton export = null;
            export = (UIButton)controls.AddButton("导出诊断包", delegate
            {
                Diagnostics.Begin(selectedSave);
                export.StartCoroutine(WaitForExport(export, status));
            });
            if (Diagnostics.IsBusy) export.StartCoroutine(WaitForExport(export, status));
            controls.AddButton("打开诊断目录", delegate { Diagnostics.OpenFolder(); ShowDiagnosticStatus(status); });
        }

        private static void ShowDiagnosticStatus(UILabel label)
        {
            string text = Diagnostics.Status;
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
            label.text = "已提交网格检查，正在等待模拟线程。";
            float started = Time.realtimeSinceStartup;
            while (label != null && Diagnostics.ProbeSequence == previous && Time.realtimeSinceStartup - started < 15f)
                yield return null;
            if (label != null) label.text = Diagnostics.ProbeSequence == previous ? "仍在等待网格检查结果，可在诊断包中查看。" : Diagnostics.LastProbe;
        }

        private static IEnumerator WaitForExport(UIButton export, UILabel status)
        {
            export.isEnabled = false;
            ShowDiagnosticStatus(status);
            while (Diagnostics.IsBusy) yield return null;
            if (export != null) export.isEnabled = true;
            if (status != null) ShowDiagnosticStatus(status);
        }

        private void CompatibilityPage(UIPanel body)
        {
            CompatibilitySnapshot snapshot = CompatibilitySnapshot.Capture();
            if (snapshot.Errors.Length != 0) Label(body, "部分模组信息读取失败");
            TableRow(body, "模组", "版本", "状态", "适配功能", true);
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
                TableRow(body, entry.Title, "—", "未检测到", "—", false);
            CompatibilityAssembly[] others = snapshot.OtherAssemblies();
            if (others.Length == 0) return;
            string title = "其他程序集（" + others.Length + "）";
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
                TableRow(list, "程序集", "版本", "状态", "适配功能", true);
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
                    feature = TmpeRecoveryCompatibility.Active ? "通行与恢复"
                        : TmpePedestrians.CrossingsActive && TmpePedestrians.ArrivalActive ? "过街及抵达"
                        : TmpePedestrians.CrossingsActive ? "过街规则" : "抵达同步";
                    if (TmpeRecoveryCompatibility.PanelActive) feature += "、移除";
                    active = TmpeRecoveryCompatibility.Active || TmpePedestrians.CrossingsActive || TmpePedestrians.ArrivalActive; break;
                case "TransferManagerCE": feature = "统计与定位"; active = PopulationCompatibility.TmceActive; break;
                case "MoreCitizenUnits": feature = "读档保留"; active = PopulationCompatibility.McuActive; break;
                case "FPSCamera": feature = "行人跟随"; active = CameraCompatibility.FpsActive; break;
                case "BrokenNodeDetector": feature = "寻路诊断"; active = CameraCompatibility.BrokenNodesActive; break;
                case "WatchIt":
                    if (item.Enabled != false && OverflowHooks.WatchItNativeProvider != null &&
                        OverflowHooks.WatchItNativeProvider.ManifestModule.ModuleVersionId == item.Build)
                        return "原生计数";
                    feature = "实例计数"; active = OverflowHooks.WatchItActive; break;
                case "LoadingScreenModRevisited": feature = "行人清理"; active = OverflowHooks.LoadRecoveryActive; break;
                case "MovableBridge": feature = "桥梁通行"; active = CitizenSignals.BridgeActive; break;
                case "NodeControllerRenewal": feature = "过街距离"; active = NodeControllerPedestrians.Active; break;
                case AdaptiveRoadObstacles.AssemblyName: feature = AdaptiveRoadObstacles.LaneRules != null ? "节点与车道道具" : "节点道具";
                    active = AdaptiveRoadObstacles.Active; break;
                default: return "—";
            }
            if (!active || item.Enabled == false) return "未启用";
            // Hook status is per assembly name. Multiple builds cannot be distinguished here.
            return buildCount == 1 ? feature : "待确认";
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
            Cell(row, version, width * 0.42f, width * 0.25f);
            Cell(row, state, width * 0.67f, width * 0.15f);
            Cell(row, feature, width * 0.82f, width * 0.18f);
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
