using System;
using System.Globalization;
using ColossalFramework;
using ColossalFramework.Math;
using ColossalFramework.UI;
using UnityEngine;

namespace MoreCitizenInstances
{
    internal enum PedestrianPickMode { None, Point, Citizen }

    internal abstract class PedestrianPickTool : ToolBase
    {
        internal static bool HandleInput(PedestrianTool owner, Event e)
        {
            if (UIView.HasModalInput() || UIView.IsInsideUI())
                return true;

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                e.Use();
                owner.StopPicking();
                return false;
            }

            if (e.button > 1 || (e.type != EventType.MouseDown && e.type != EventType.MouseUp))
                return true;

            bool released = e.type == EventType.MouseUp;
            bool cancel = e.button == 1;
            e.Use();
            if (!released)
                return false;
            if (cancel)
            {
                owner.StopPicking();
                return false;
            }

            Camera camera = Camera.main;
            if (camera == null)
                return false;

            Ray ray = camera.ScreenPointToRay(Input.mousePosition);
            if (owner.PickMode == PedestrianPickMode.Citizen)
            {
                Segment3 line = new Segment3(ray.origin, ray.GetPoint(camera.farClipPlane));
                Vector3 hit;
                ushort id;
                CitizenInstance.Flags ignore = CitizenInstance.Flags.Deleted | CitizenInstance.Flags.InsideBuilding;
                bool nativeHit = Singleton<CitizenManager>.instance.RayCast(line, ignore, out hit, out id);
                PedestrianSelection high;
                float highDistance;
                if (HighPedestrianRenderer.TryPick(ray, nativeHit ? Vector3.Distance(ray.origin, hit) : camera.farClipPlane,
                    out high, out highDistance))
                    owner.SelectPedestrian(high);
                else if (nativeHit)
                    owner.SelectCitizen(id);
                else
                    owner.SetStatus(ModLanguage.Text("未点中行人。请拉近镜头后重试。", "No pedestrian selected. Zoom in and try again."));
                return false;
            }

            RaycastInput input = new RaycastInput(ray, camera.farClipPlane);
            input.m_netService = new RaycastService(ItemClass.Service.Road, ItemClass.SubService.None, ItemClass.Layer.Default);
            input.m_netService2 = new RaycastService(ItemClass.Service.Beautification, ItemClass.SubService.None, ItemClass.Layer.Default);
            input.m_ignoreNodeFlags = NetNode.Flags.None;
            input.m_ignoreSegmentFlags = NetSegment.Flags.None;
            RaycastOutput result;
            if (RayCast(input, out result))
                owner.SelectPoint(result.m_hitPos);
            else
                owner.SetStatus(ModLanguage.Text("没有点中地面或道路。", "No ground or road was hit."));
            return false;
        }

        internal static void RenderSelection(PedestrianTool owner, RenderManager.CameraInfo cameraInfo)
        {
            Vector3? point = owner.TargetPoint;
            if (point.HasValue)
                Circle(cameraInfo, point.Value, new Color32(70, 210, 255, 240), 5f);

            CitizenManager manager = Singleton<CitizenManager>.instance;
            PedestrianSelection selection = owner.Selection;
            Vector3 position;
            if (selection.InstanceId >= HighInstancePool.FirstId && HighPedestrianRenderer.TryGetPosition(selection, out position))
                Circle(cameraInfo, position, new Color32(255, 192, 48, 245), 3f);
            else if (selection.IsCurrent(manager))
                Circle(cameraInfo, manager.m_instances.m_buffer[selection.InstanceId].GetLastFramePosition(),
                    new Color32(255, 192, 48, 245), 3f);
        }

        private static void Circle(RenderManager.CameraInfo camera, Vector3 point, Color color, float size)
        {
            Singleton<RenderManager>.instance.OverlayEffect.DrawCircle(camera, color, point, size,
                point.y - 1f, point.y + 1f, true, true);
        }
    }

    internal sealed class PedestrianTool : MonoBehaviour
    {
        private static PedestrianTool openTool;

        private UIPanel panel;
        private UILabel readout;
        private UILabel status;
        private UITextField requestedId;
        private UIButton spawn;
        private UIButton walk;
        private UIButton delete;
        private UIButton locate;
        private PedestrianSession session;
        private DefaultTool pickingTool;
        private ToolBase previousTool;
        private bool pending;
        private bool confirmDelete;
        private volatile PedestrianResult commandResult;
        private PedestrianResult displayedRoute;

        internal PedestrianPickMode PickMode { get; private set; }
        internal Vector3? TargetPoint { get; private set; }
        internal PedestrianSelection Selection { get; private set; }

        internal static void Open()
        {
            PedestrianSession current = ProbeLoading.Pedestrians;
            if (current == null)
            {
                Debug.Log("[MoreCitizenInstances] 请先加载一座城市，再打开行人测试工具。");
                return;
            }

            if (!ResidentSelection.Active)
            {
                Diagnostics.Record("行人测试工具不可用 · 原版地图工具接入未就绪。");
                return;
            }

            OptionsMainPanel options = UIView.library.Get<OptionsMainPanel>("OptionsPanel");
            if (options != null && options.component.isVisible)
                options.OnClosed();

            if (openTool != null)
            {
                if (openTool.panel != null)
                    openTool.panel.BringToFront();
                return;
            }

            GameObject host = new GameObject("MCI Pedestrian Test");
            openTool = host.AddComponent<PedestrianTool>();
            openTool.session = current;
        }

        internal static void Close()
        {
            if (openTool == null)
                return;

            PedestrianTool tool = openTool;
            openTool = null;
            tool.StopPicking();
            if (tool.panel != null)
                tool.panel.Hide();
            Destroy(tool.gameObject);
        }

        private void Start()
        {
            BuildPanel();
        }

        internal static void RefreshLanguage()
        {
            PedestrianTool tool = openTool;
            if (tool == null || tool.panel == null) return;
            UIPanel previous = tool.panel;
            Vector3 position = previous.relativePosition;
            string requested = tool.requestedId.text;
            previous.Hide();
            tool.BuildPanel();
            tool.panel.relativePosition = position;
            tool.requestedId.text = requested;
            tool.displayedRoute = tool.Selection.InstanceId >= HighInstancePool.FirstId
                ? tool.session.High.RouteResult : tool.session.RouteResult;
            Destroy(previous.gameObject);
        }

        private void BuildPanel()
        {
            UIView view = UIView.GetAView();
            panel = (UIPanel)view.AddUIComponent(typeof(UIPanel));
            panel.name = "MCIPedestrianTest";
            panel.backgroundSprite = "MenuPanel2";
            panel.isInteractive = true;
            panel.size = new Vector2(426f, 276f);
            panel.relativePosition = new Vector3(Mathf.Clamp(view.fixedWidth - panel.width - 26f, 0f, 820f), 90f);

            Label(14, 11, 300, 26, ModLanguage.Text("行人测试工具", "Pedestrian Test Tool"));
            Button(350, 6, 64, ModLanguage.Text("关闭", "Close"), Close);
            UIDragHandle drag = panel.AddUIComponent<UIDragHandle>();
            drag.target = panel;
            drag.relativePosition = Vector3.zero;
            drag.size = new Vector2(342f, 35f);
            drag.isInteractive = true;
            drag.constrainToScreen = true;
            drag.BringToFront();

            Button(12, 40, 112, ModLanguage.Text("选择地图点位", "Pick map point"), delegate { BeginPicking(PedestrianPickMode.Point); });
            Button(132, 40, 112, ModLanguage.Text("选择市民", "Pick pedestrian"), delegate { BeginPicking(PedestrianPickMode.Citizen); });
            Label(254, 44, 160, 24, ModLanguage.Text("实例 ID（可选）", "Instance ID (optional)"));
            requestedId = InstanceIdField.Add(panel, new Vector3(254, 69), new Vector2(160, 28));
            requestedId.tooltip = ModLanguage.Text("留空自动分配。原版 1–65535，高位 65536–131071。", "Leave blank for automatic assignment. Native: 1–65535. High: 65536–131071.");

            spawn = Button(12, 106, 127, ModLanguage.Text("在点位生成", "Spawn at point"), Spawn);
            walk = Button(147, 106, 127, ModLanguage.Text("步行至点位", "Walk to point"), Walk);
            delete = Button(282, 106, 132, ModLanguage.Text("删除所选市民", "Delete pedestrian"), Delete);
            locate = Button(12, 142, 402, ModLanguage.Text("定位最近自然生成的高位行人", "Locate Latest Naturally Spawned High-ID Pedestrian"), LocateLatestNatural);
            readout = Label(12, 181, 402, 32, "");
            status = Label(12, 217, 402, 54, ModLanguage.Text("选点后可生成行人。地图选人后可移动或删除。", "Pick a point to spawn a pedestrian, or pick a pedestrian to move or delete."));
            Refresh();
        }

        private void OnDestroy()
        {
            StopPicking();
            if (panel != null)
                Destroy(panel.gameObject);
            if (openTool == this)
                openTool = null;
        }

        private void Update()
        {
            if (panel == null || session == null)
                return;

            ToolController controller = ToolsModifierControl.toolController;
            if (PickMode != PedestrianPickMode.None && (controller == null || controller.CurrentTool != pickingTool))
                StopPicking();

            PedestrianResult command = commandResult;
            if (pending && command != null)
            {
                pending = false;
                if (command.Selection.HasValue)
                    SetSelection(command.Selection.Value);
                SetStatus(command.Text);
                Refresh();
            }

            PedestrianResult route = Selection.InstanceId >= HighInstancePool.FirstId ? session.High.RouteResult : session.RouteResult;
            if (route != displayedRoute)
            {
                displayedRoute = route;
                if (route != null && !pending && PickMode == PedestrianPickMode.None && !confirmDelete)
                    SetStatus(route.Text);
            }
        }

        internal void SelectPoint(Vector3 point)
        {
            TargetPoint = point;
            confirmDelete = false;
            StopPicking();
            SetStatus(ModLanguage.Text("已选择点位。可生成行人，或让所选行人步行到这里。", "Point selected. Spawn a pedestrian or send the selected pedestrian here."));
            Refresh();
        }

        internal void SelectCitizen(ushort id)
        {
            PedestrianSelection selection;
            if (!PedestrianSelection.TryRead(Singleton<CitizenManager>.instance, id, out selection))
            {
                SetStatus(ModLanguage.Text("请点击正在地面步行的普通居民。", "Click an ordinary resident walking at ground level."));
                return;
            }

            SelectPedestrian(selection);
        }

        internal void SelectPedestrian(PedestrianSelection selection)
        {
            SetSelection(selection);
            StopPicking();
            SetStatus(ModLanguage.Text("已选中 ", "Selected ") + selection.Label);
            Refresh();
        }

        private void SetSelection(PedestrianSelection selection)
        {
            Selection = selection;
            confirmDelete = false;
            displayedRoute = selection.InstanceId >= HighInstancePool.FirstId ? session.High.RouteResult : session.RouteResult;
        }

        private void LocateLatestNatural()
        {
            if (pending || session != ProbeLoading.Pedestrians) return;
            PedestrianSelection selection;
            Vector3 position;
            if (!session.High.TryGetLatestNatural(out selection) || !HighPedestrianRenderer.TryGetPosition(selection, out position))
            {
                SetStatus(ModLanguage.Text("当前没有可定位的自然生成高位行人。", "No naturally spawned high-ID pedestrian is available."));
                return;
            }

            var resident = InstanceID.Empty;
            resident.Citizen = selection.CitizenId;
            CameraController camera = ToolsModifierControl.cameraController;
            if (camera == null || !ResidentSelection.TryOpenResidentPanel(resident, position))
            {
                SetStatus(ModLanguage.Text("无法打开该居民的面板，请重试。", "Could not open this resident's panel. Try again."));
                return;
            }
            camera.SetTarget(resident, position, true);
            SelectPedestrian(selection);
            SetStatus(ModLanguage.Text("已定位自然生成的高位行人 · ", "Located naturally spawned high-ID pedestrian · ") + selection.Label);
        }

        internal static bool BeforeMapInput(DefaultTool __instance, Event __0)
        {
            PedestrianTool tool = openTool;
            return tool == null || tool.PickMode == PedestrianPickMode.None || tool.pickingTool != __instance ||
                tool.session != ProbeLoading.Pedestrians || PedestrianPickTool.HandleInput(tool, __0);
        }

        internal static void AfterMapOverlay(RenderManager.CameraInfo __0)
        {
            PedestrianTool tool = openTool;
            if (tool != null && __0 != null && tool.session == ProbeLoading.Pedestrians)
                PedestrianPickTool.RenderSelection(tool, __0);
        }

        internal void SetStatus(string text)
        {
            if (status != null)
                status.text = text;
        }

        internal void StopPicking()
        {
            if (PickMode == PedestrianPickMode.None)
                return;

            PickMode = PedestrianPickMode.None;
            ToolController controller = ToolsModifierControl.toolController;
            if (pickingTool != null && controller != null && controller.CurrentTool == pickingTool && previousTool != null)
                controller.CurrentTool = previousTool;
            pickingTool = null;
            previousTool = null;
            Refresh();
        }

        private void BeginPicking(PedestrianPickMode mode)
        {
            if (pending)
                return;

            ToolController controller = ToolsModifierControl.toolController;
            DefaultTool defaultTool = ToolsModifierControl.GetTool<DefaultTool>();
            if (controller == null || defaultTool == null)
                return;

            confirmDelete = false;
            if (controller.CurrentTool != defaultTool)
                previousTool = controller.CurrentTool;
            pickingTool = defaultTool;
            PickMode = mode;
            if (controller.CurrentTool != defaultTool) controller.CurrentTool = defaultTool;
            SetStatus(mode == PedestrianPickMode.Point ? ModLanguage.Text("左键点选道路或地面 · 右键或 Esc 取消", "Left-click a road or the ground. Right-click or Esc to cancel.")
                : ModLanguage.Text("左键点选普通行人 · 右键或 Esc 取消", "Left-click a pedestrian. Right-click or Esc to cancel."));
            Refresh();
        }

        private void Spawn()
        {
            uint id;
            if (!TryParseInstanceId(requestedId.text, out id))
            {
                SetStatus(ModLanguage.Text("请输入 1–131071 的空闲实例 ID，或留空自动分配。", "Enter a free instance ID from 1 to 131071, or leave it blank."));
                return;
            }

            if (!TargetPoint.HasValue)
                return;
            Vector3 point = TargetPoint.Value;
            Enqueue(delegate(PedestrianSession current) { return current.Spawn(point, id); });
        }

        internal static bool TryParseInstanceId(string text, out uint id)
        {
            id = 0;
            if (String.IsNullOrEmpty(text)) return true;
            return UInt32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id)
                && id > 0 && id <= HighPedestrians.LastId;
        }

        private void Walk()
        {
            if (!TargetPoint.HasValue || Selection.InstanceId == 0)
                return;
            PedestrianSelection selection = Selection;
            Vector3 point = TargetPoint.Value;
            Enqueue(delegate(PedestrianSession current) { return current.Walk(selection, point); });
        }

        private void Delete()
        {
            if (Selection.InstanceId == 0)
                return;
            if (!confirmDelete)
            {
                confirmDelete = true;
                SetStatus(ModLanguage.Text("再次点击确认删除 ", "Click again to delete ") + Selection.Label + ModLanguage.Text("，包括市民记录。", " and their citizen record."));
                Refresh();
                return;
            }

            PedestrianSelection selection = Selection;
            Enqueue(delegate(PedestrianSession current) { return current.Delete(selection); });
        }

        private void Enqueue(Func<PedestrianSession, PedestrianResult> command)
        {
            PedestrianSession current = session;
            if (pending || current == null || current != ProbeLoading.Pedestrians)
                return;

            confirmDelete = false;
            StopPicking();
            pending = true;
            commandResult = null;
            SetStatus(ModLanguage.Text("已提交操作，等待模拟线程处理。", "Action queued. Waiting for the simulation thread."));
            Refresh();
            Singleton<SimulationManager>.instance.AddAction(delegate
            {
                if (current != ProbeLoading.Pedestrians)
                    return;

                try
                {
                    PedestrianResult result = command(current);
                    commandResult = result;
                    Diagnostics.Record(result.Text);
                    Debug.Log("[MoreCitizenInstances] " + result.Text);
                }
                catch (Exception exception)
                {
                    Diagnostics.Record(exception.ToString());
                    commandResult = new PedestrianResult(ModLanguage.Text("操作失败，详情见 output_log.txt。", "Action failed. See output_log.txt for details."));
                    Debug.LogException(exception);
                }
            });
        }

        private void Refresh()
        {
            if (readout == null)
                return;

            string selected = Selection.InstanceId == 0 ? ModLanguage.Text("未选中市民", "No pedestrian selected") : Selection.Label;
            readout.text = selected + "\n" + (TargetPoint.HasValue
                ? ModLanguage.Text("点位 ", "Point ") + TargetPoint.Value.ToString("F1") : ModLanguage.Text("未选择点位", "No point selected"));
            bool ready = !pending && PickMode == PedestrianPickMode.None;
            spawn.isEnabled = ready && TargetPoint.HasValue;
            walk.isEnabled = ready && TargetPoint.HasValue && Selection.InstanceId != 0;
            delete.isEnabled = ready && Selection.InstanceId != 0;
            locate.isEnabled = ready;
            delete.text = confirmDelete ? ModLanguage.Text("确认删除", "Confirm deletion") : ModLanguage.Text("删除所选市民", "Delete pedestrian");
        }

        private UILabel Label(float x, float y, float width, float height, string text)
        {
            UILabel label = panel.AddUIComponent<UILabel>();
            label.relativePosition = new Vector3(x, y);
            label.size = new Vector2(width, height);
            label.autoSize = false;
            label.wordWrap = true;
            label.textScale = 0.87f;
            label.text = text;
            return label;
        }

        private UIButton Button(float x, float y, float width, string text, Action click)
        {
            UIButton button = panel.AddUIComponent<UIButton>();
            button.relativePosition = new Vector3(x, y);
            button.size = new Vector2(width, 28f);
            button.text = text;
            button.textScale = 0.82f;
            button.normalBgSprite = "ButtonMenu";
            button.hoveredBgSprite = "ButtonMenuHovered";
            button.pressedBgSprite = "ButtonMenuPressed";
            button.disabledBgSprite = "ButtonMenuDisabled";
            button.eventClicked += delegate { click(); };
            return button;
        }
    }
}
