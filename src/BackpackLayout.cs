using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using StackPanel = XUi.StackPanel;

[HarmonyPatch]
internal static class BackpackLayoutPatch
{
    private static readonly ConditionalWeakTable<XUi, BackpackLayout> Layouts =
        new ConditionalWeakTable<XUi, BackpackLayout>();

    [HarmonyPrefix, HarmonyPatch(typeof(XUi), nameof(XUi.calculateWindowGroupLayout))]
    private static bool Layout(XUi __instance, XUiWindowGroup __0) =>
        __0 == null || !__0.HasStackPanelWindows() || GetLayout(__instance)?.Recenter(__0) != true;

    [HarmonyPrefix, HarmonyPatch(typeof(XUi), nameof(XUi.SetScale))]
    private static bool SetScale(XUi __instance, float __0) =>
        !Layouts.TryGetValue(__instance, out BackpackLayout layout) || !layout.DeferScale(__0);

    [HarmonyPrefix, HarmonyPatch(typeof(XUiView), nameof(XUiView.IsVisible), MethodType.Setter)]
    private static void BeforeVisibilityChange(XUiView __instance, bool __0, out bool __state) =>
        __state = __instance is XUiV_Window && __instance.IsVisible != __0;

    [HarmonyPostfix, HarmonyPatch(typeof(XUiView), nameof(XUiView.IsVisible), MethodType.Setter)]
    private static void AfterVisibilityChange(XUiView __instance, bool __state)
    {
        if (__state && Layouts.TryGetValue(__instance.xui, out BackpackLayout layout))
            layout.WindowChanged((XUiV_Window)__instance);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(XUiView), nameof(XUiView.Size), MethodType.Setter)]
    private static void BeforeSizeChange(XUiView __instance, Vector2i __0, out bool __state) =>
        __state = __instance is XUiV_Window && (__instance.Size.x != __0.x || __instance.Size.y != __0.y);

    [HarmonyPostfix, HarmonyPatch(typeof(XUiView), nameof(XUiView.Size), MethodType.Setter)]
    private static void AfterSizeChange(XUiView __instance, bool __state)
    {
        if (__state && Layouts.TryGetValue(__instance.xui, out BackpackLayout layout))
            layout.WindowChanged((XUiV_Window)__instance, false);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(XUi), nameof(XUi.OnUpdateDeltaTime))]
    private static void Update(XUi __instance) => GetLayout(__instance)?.Update();

    [HarmonyPostfix, HarmonyPatch(typeof(XUiWindowGroup), nameof(XUiWindowGroup.OnClose))]
    private static void Close(XUiWindowGroup __instance)
    {
        if (__instance.Id == "backpack" && Layouts.TryGetValue(__instance.xui, out BackpackLayout layout))
            layout.Close();
    }

    private static BackpackLayout GetLayout(XUi xui)
    {
        if (xui.stackPanelRoot == null || xui.playerUI?.windowManager?.IsWindowOpen("backpack") != true)
            return null;

        if (Layouts.TryGetValue(xui, out BackpackLayout layout))
            return layout.IsOpen ? layout : null;

        XUiWindowGroup backpack = xui.GetWindowGroupById("backpack");
        if (backpack?.isShowing != true)
            return null;
        XUiController tabs = backpack.Controller?.GetChildById("windowFlRightTabs");
        if (!(tabs?.ViewComponent is XUiV_Window tabWindow) || tabWindow.UiTransform == null ||
            !(tabs.GetChildById("flRightDetails") is XUiC_SimpleButton detailsTab) ||
            !(tabs.GetChildById("flRightOperations") is XUiC_SimpleButton operationsTab))
            return null;

        return Layouts.GetValue(xui, _ => new BackpackLayout(xui, backpack, tabWindow, detailsTab, operationsTab));
    }
}

internal sealed class BackpackLayout
{
    // The native paging header extends 52 units below the top anchor.
    private const int HeaderClearance = 52;
    private readonly XUi xui;
    private readonly XUiWindowGroup backpack;
    private readonly XUiV_Window tabs;
    private readonly XUiC_SimpleButton detailsTab;
    private readonly XUiC_SimpleButton operationsTab;
    private readonly StackPanel left;
    private readonly StackPanel center;
    private readonly StackPanel right;
    private readonly List<XUiV_Window> leftWindows = new List<XUiV_Window>();
    private readonly List<XUiV_Window> centerWindows = new List<XUiV_Window>();
    private readonly List<XUiV_Window> details = new List<XUiV_Window>();
    private readonly List<XUiV_Window> operations = new List<XUiV_Window>();
    private readonly HashSet<XUiV_Window> hidden = new HashSet<XUiV_Window>();
    private readonly List<XUiV_Window> nextHidden = new List<XUiV_Window>();
    private XUiWindowGroup requestedGroup;
    private XUiWindowGroup appliedGroup;
    private XUiV_Window lastDetail;
    private Rect appliedViewport;
    private bool requestedDetailPage;
    private bool detailPage;
    private bool compact;
    private bool dirty = true;
    private bool applying;
    private int appliedBodyY;
    private float appliedScale;
    private float? deferredScale;

    public BackpackLayout(XUi xui, XUiWindowGroup backpack, XUiV_Window tabs,
        XUiC_SimpleButton detailsTab, XUiC_SimpleButton operationsTab)
    {
        this.xui = xui;
        this.backpack = backpack;
        this.tabs = tabs;
        left = xui.StackPanels.dict["Left"];
        center = xui.StackPanels.dict["Center"];
        right = xui.StackPanels.dict["Right"];
        this.detailsTab = detailsTab;
        this.operationsTab = operationsTab;
        detailsTab.OnPressed += (_, _) => SelectPage(true);
        operationsTab.OnPressed += (_, _) => SelectPage(false);
    }

    private bool HoldingItem => xui.DragAndDropWindow?.CurrentStack?.IsEmpty() == false;
    private bool FreezeLayout => appliedGroup != null && HoldingItem;
    public bool IsOpen => backpack.isShowing;

    public bool Recenter(XUiWindowGroup group)
    {
        if (!group.isShowing)
            return true;

        if (group != backpack)
            requestedGroup = group;

        dirty = true;
        if (FreezeLayout || applying)
            return true;

        return Apply(CurrentGroup(), GetViewport());
    }

    public bool DeferScale(float scale)
    {
        if (!FreezeLayout)
            return false;

        if (!deferredScale.HasValue || scale > 0f)
            deferredScale = scale;
        return true;
    }

    public void WindowChanged(XUiV_Window window, bool visibilityChanged = true)
    {
        if (applying || window == tabs || !window.IsInStackPanel)
            return;
        XUiWindowGroup owner = window.Controller?.WindowGroup;
        if (owner?.isShowing != true)
            return;

        dirty = true;
        if (!visibilityChanged || !window.IsVisible || window.UiTransform?.parent != right.Transform)
            return;

        bool isDetail = window.Controller is XUiC_InfoWindow;
        bool isEmpty = window.Controller is XUiC_EmptyInfoWindow;
        if (isDetail && !isEmpty)
            lastDetail = window;

        if (!FreezeLayout)
            return;

        bool pageVisible = !compact || detailPage == isDetail;
        bool hasSlot = isDetail ? details.Contains(window) : operations.Contains(window);
        if (!pageVisible || !hasSlot || (isEmpty && VisibleDetail() != null))
        {
            HideWindow(window);
        }
        else if (isDetail)
        {
            foreach (XUiV_Window detail in details)
            {
                if (detail != window && detail.IsVisible)
                    HideWindow(detail);
            }
            PositionWindow(window, 0, appliedBodyY);
            if (hidden.Remove(window))
                Present(window, true);
        }
    }

    public void Update()
    {
        if (FreezeLayout || applying)
            return;

        ApplyDeferredScale();
        XUiWindowGroup group = CurrentGroup();
        Rect viewport = GetViewport();
        if (dirty || group != appliedGroup || viewport != appliedViewport || appliedScale != xui.defaultStackPanelScale)
            Apply(group, viewport);
    }

    public void Close()
    {
        foreach (XUiV_Window window in hidden)
            Present(window, window.IsVisible);
        hidden.Clear();
        tabs.IsVisible = false;
        requestedGroup = null;
        appliedGroup = null;
        lastDetail = null;
        requestedDetailPage = false;
        detailPage = false;
        compact = false;
        dirty = true;
        ApplyDeferredScale();
    }

    private void ApplyDeferredScale()
    {
        if (!deferredScale.HasValue)
            return;
        float scale = deferredScale.Value;
        deferredScale = null;
        xui.SetScale(scale);
    }

    private void SelectPage(bool showDetails)
    {
        if (HoldingItem || !compact || requestedDetailPage == showDetails)
            return;
        requestedDetailPage = showDetails;
        dirty = true;
    }

    private XUiWindowGroup CurrentGroup()
    {
        if (requestedGroup?.isShowing == true)
            return requestedGroup;

        // The vanilla global recenter visits the open groups in this order.
        requestedGroup = null;
        foreach (XUiWindowGroup group in xui.WindowGroups)
        {
            if (group != backpack && group.isShowing && group.HasStackPanelWindows())
                requestedGroup = group;
        }
        return requestedGroup ?? backpack;
    }

    private Rect GetViewport()
    {
        Camera camera = xui.playerUI.camera;
        Transform root = xui.stackPanelRoot;
        if (camera == null || root.parent == null)
            return default;

        float depth = camera.WorldToViewportPoint(root.position).z;
        Vector3 bottomLeft = root.parent.InverseTransformPoint(camera.ViewportToWorldPoint(new Vector3(0f, 0f, depth)));
        Vector3 topRight = root.parent.InverseTransformPoint(camera.ViewportToWorldPoint(new Vector3(1f, 1f, depth)));
        return Rect.MinMaxRect(bottomLeft.x, bottomLeft.y, topRight.x, topRight.y);
    }

    private bool Apply(XUiWindowGroup group, Rect viewport)
    {
        int gap = Math.Max(0, group.StackPanelPadding);
        float top = Mathf.Min(group.StackPanelYOffset, viewport.yMax - HeaderClearance - gap);
        float availableWidth = viewport.width - 2 * gap;
        float availableHeight = top - viewport.yMin - gap;
        float preferredScale = xui.defaultStackPanelScale;
        if (viewport.width <= 0f || viewport.height <= 0f || availableWidth <= 0f ||
            availableHeight <= 0f || preferredScale <= 0f)
            return false;

        applying = true;
        try
        {
            leftWindows.Clear();
            centerWindows.Clear();
            details.Clear();
            operations.Clear();
            Collect(group);
            if (group != backpack)
                Collect(backpack);

            XUiV_Window activeDetail = ResolveDetail();
            Vector2Int leftSize = Measure(leftWindows, gap);
            Vector2Int centerSize = Measure(centerWindows, gap);
            Vector2Int detailSize = MeasureDetails();
            Vector2Int operationSize = Measure(operations, gap);
            int centerX = AfterColumn(0, leftSize.x, centerSize.x, gap);
            int baseWidth = centerX + centerSize.x;
            int rightGap = baseWidth > 0 && (detailSize.x > 0 || operationSize.x > 0) ? gap : 0;
            int rightX = baseWidth + rightGap;
            int operationX = AfterColumn(0, detailSize.x, operationSize.x, gap);
            int rightWidth = operationX + operationSize.x;
            int rightHeight = Math.Max(detailSize.y, operationSize.y);
            int baseHeight = Math.Max(leftSize.y, centerSize.y);

            compact = detailSize.x > 0 && operationSize.x > 0 &&
                ((rightX + rightWidth) * preferredScale > availableWidth ||
                 Math.Max(baseHeight, rightHeight) * preferredScale > availableHeight);
            if (group != appliedGroup)
                requestedDetailPage = false;
            detailPage = requestedDetailPage;

            bool showDetails = !compact || detailPage;
            bool showOperations = !compact || !detailPage;
            int bodyY = 0;
            if (compact)
            {
                rightWidth = Math.Max(tabs.Size.x, Math.Max(detailSize.x, operationSize.x));
                bodyY = -(tabs.Size.y + gap);
                rightHeight -= bodyY;
                operationX = 0;
            }

            int width = rightX + rightWidth;
            int height = Math.Max(baseHeight, rightHeight);
            float fit = Mathf.Min(preferredScale,
                Mathf.Min(availableWidth / Math.Max(1, width), availableHeight / Math.Max(1, height)));
            Transform root = xui.stackPanelRoot;
            root.localScale = Vector3.one * fit;
            root.localPosition = new Vector3(viewport.center.x - width * fit * 0.5f, top, root.localPosition.z);
            PositionPanel(left, 0, group.LeftPanelVAlignTop ? 0 : leftSize.y - height, leftSize, leftWindows.Count);
            PositionPanel(center, centerX, 0, centerSize, centerWindows.Count);
            PositionPanel(right, rightX, group.RightPanelVAlignTop ? 0 : rightHeight - height,
                new Vector2Int(rightWidth, rightHeight), (showOperations ? operations.Count : 0) +
                (showDetails && activeDetail != null ? 1 : 0) + (compact ? 1 : 0));

            Arrange(leftWindows, 0, 0, gap);
            Arrange(centerWindows, 0, 0, gap);
            Arrange(operations, operationX, bodyY, gap);
            if (activeDetail != null)
                PositionWindow(activeDetail, 0, bodyY);

            tabs.IsVisible = compact;
            if (compact)
            {
                PositionWindow(tabs, 0, 0);
                detailsTab.Button.Selected = detailPage;
                operationsTab.Button.Selected = !detailPage;
            }
            ApplyPage(activeDetail, showDetails, showOperations);
            appliedGroup = group;
            appliedBodyY = bodyY;
            appliedViewport = viewport;
            appliedScale = preferredScale;
            dirty = false;
            return true;
        }
        finally
        {
            applying = false;
        }
    }

    private void Collect(XUiWindowGroup group)
    {
        foreach (XUiController controller in group.Controller.Children)
        {
            if (!(controller.ViewComponent is XUiV_Window window) || window == tabs ||
                window.UiTransform == null || window.Size.y <= 0)
                continue;

            Transform parent = window.UiTransform.parent;
            if (parent == right.Transform && controller is XUiC_InfoWindow)
                details.Add(window);
            else if (parent == right.Transform && window.IsVisible)
                operations.Add(window);
            else if (window.IsActiveInHierarchy)
            {
                if (parent == left.Transform)
                    leftWindows.Add(window);
                else if (parent == center.Transform)
                    centerWindows.Add(window);
            }
        }
    }

    private XUiV_Window ResolveDetail()
    {
        XUiV_Window active = VisibleDetail() ??
            details.Find(window => window.IsVisible && window.Controller is XUiC_EmptyInfoWindow);

        foreach (XUiV_Window window in details)
        {
            if (window != active && window.IsVisible)
                window.IsVisible = false;
        }
        return active;
    }

    private XUiV_Window VisibleDetail()
    {
        if (lastDetail?.IsVisible == true && details.Contains(lastDetail))
            return lastDetail;
        return details.Find(window => window.IsVisible && !(window.Controller is XUiC_EmptyInfoWindow));
    }

    private void ApplyPage(XUiV_Window activeDetail, bool showDetails, bool showOperations)
    {
        nextHidden.Clear();
        if (!showDetails && activeDetail != null)
            nextHidden.Add(activeDetail);
        if (!showOperations)
            nextHidden.AddRange(operations);

        foreach (XUiV_Window window in hidden)
        {
            if (!nextHidden.Contains(window))
                Present(window, window.IsVisible);
        }
        hidden.Clear();
        foreach (XUiV_Window window in nextHidden)
            HideWindow(window);

        var cursor = xui.playerUI.CursorController;
        if (cursor?.HoverTarget?.IsActiveInHierarchy == false)
            cursor.HoverTarget = null;
        if (cursor?.navigationTarget?.IsActiveInHierarchy == false)
        {
            if (compact)
                cursor.SetNavigationTarget(detailPage ? detailsTab.Button : operationsTab.Button);
            else
                xui.playerUI.RefreshNavigationTarget();
        }
    }

    private void HideWindow(XUiV_Window window)
    {
        hidden.Add(window);
        Present(window, false);
    }

    private void Present(XUiV_Window window, bool present)
    {
        // The native IsVisible setter deselects details. Paging only changes presentation.
        GameObject view = window.UiTransform.gameObject;
        if (view.activeSelf == present)
            return;
        view.SetActive(present);
        if (window.IsCursorArea)
        {
            if (present)
                xui.UpdateWindowSoftCursorBounds(window);
            else
                xui.RemoveWindowFromSoftCursorBounds(window);
        }
    }

    private Vector2Int MeasureDetails()
    {
        // Reserve the same space when selection moves between details of different heights.
        Vector2Int size = Vector2Int.zero;
        foreach (XUiV_Window window in details)
        {
            size.x = Math.Max(size.x, window.Size.x);
            size.y = Math.Max(size.y, window.Size.y);
        }
        return size;
    }

    private static Vector2Int Measure(List<XUiV_Window> windows, int gap)
    {
        Vector2Int size = new Vector2Int(0, gap * Math.Max(0, windows.Count - 1));
        foreach (XUiV_Window window in windows)
        {
            size.x = Math.Max(size.x, window.Size.x);
            size.y += window.Size.y;
        }
        return size;
    }

    private static int AfterColumn(int x, int width, int nextWidth, int gap) =>
        x + width + (width > 0 && nextWidth > 0 ? gap : 0);

    private static void PositionPanel(StackPanel panel, int x, int y, Vector2Int size, int count)
    {
        panel.Size = size;
        panel.WindowCount = count;
        panel.Transform.localPosition = new Vector3(x, y, 0f);
    }

    private static void Arrange(List<XUiV_Window> windows, int x, int y, int gap)
    {
        foreach (XUiV_Window window in windows)
        {
            PositionWindow(window, x, y);
            y -= window.Size.y + gap;
        }
    }

    private static void PositionWindow(XUiV_Window window, int x, int y)
    {
        window.Position = new Vector2i(x, y);
        window.UiTransform.localPosition = new Vector3(x, y, 0f);
    }
}
