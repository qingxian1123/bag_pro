using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

internal sealed class CategoryView
{
    private const int SlotsPerPage = 112;
    private const int ResultsPerPage = 98;

    private static readonly string[] CategoryKeys =
    {
        "flBagWeapons", "lblCategoryAmmo", "flBagTools", "flBagMedical", "lblCategoryFood",
        "lblCategoryResources", "lblCategoryBuilding", "flBagOther"
    };

    private readonly XUiC_BackpackWindow window;
    private readonly XUiC_Backpack backpack;
    private readonly XUiC_TabSelector tabs;
    private readonly XUiView nativePages;
    private readonly XUiC_ContainerStandardControls nativeActions;
    private readonly XUiView nativeCategoryButton;
    private readonly XUiView categoryRail;
    private readonly XUiView searchBar;
    private readonly XUiView resultsPanel;
    private readonly XUiC_TextInput search;
    private readonly XUiV_Label categoryName;
    private readonly XUiV_Label resultPage;
    private readonly XUiV_Label empty;
    private readonly XUiV_Label selectionSource;
    private readonly XUiC_SimpleButton previous;
    private readonly XUiC_SimpleButton next;
    private readonly XUiC_SimpleButton locate;
    private readonly XUiV_Button[] categoryButtons = new XUiV_Button[CategoryKeys.Length];
    private readonly ResultCell[] cells = new ResultCell[ResultsPerPage];
    private readonly List<InventoryEntry> inventory = new List<InventoryEntry>();
    private readonly List<InventoryEntry> matches = new List<InventoryEntry>();

    private XUiM_PlayerInventory playerInventory;
    private XUiC_ItemInfoWindow previewWindow;
    private ItemStack previewStack;
    private InventoryEntry selected;
    private Category? category;
    private bool inventoryDirty;
    private bool open;
    private int page;
    private string appliedSearch;

    public CategoryView(XUiC_BackpackWindow window)
    {
        this.window = window;
        backpack = Require<XUiC_Backpack>(window, "content");
        tabs = Require<XUiC_TabSelector>(window, "flBackpackPages");
        nativePages = RequireView<XUiView>(tabs, "tabsContents");
        nativeActions = Require<XUiC_ContainerStandardControls>(window, "actions");
        nativeCategoryButton = RequireView<XUiView>(nativeActions, "btnFilterCategory");
        categoryRail = RequireView<XUiView>(window, "flCategoryRail");
        searchBar = RequireView<XUiView>(window, "flCategorySearchBar");
        resultsPanel = RequireView<XUiView>(window, "flCategoryResults");
        search = Require<XUiC_TextInput>(window, "flCategorySearch");
        categoryName = RequireView<XUiV_Label>(window, "flCategoryName");
        resultPage = RequireView<XUiV_Label>(window, "flCategoryPage");
        empty = RequireView<XUiV_Label>(window, "flCategoryEmpty");
        selectionSource = RequireView<XUiV_Label>(window, "flCategorySource");
        previous = Require<XUiC_SimpleButton>(window, "flCategoryPrevious");
        next = Require<XUiC_SimpleButton>(window, "flCategoryNext");
        locate = Require<XUiC_SimpleButton>(window, "flCategoryLocate");

        for (int i = 0; i < categoryButtons.Length; i++)
            categoryButtons[i] = RequireView<XUiV_Button>(window, "flCategory" + i);

        XUiController grid = Require<XUiController>(window, "flCategoryGrid");
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new ResultCell(Require<XUiController>(grid, "flCategoryCell" + i));

        XUiC_SimpleButton[] pageButtons = Require<XUiController>(tabs, "tabsHeader").GetChildrenByType<XUiC_SimpleButton>(null);
        if (pageButtons.Length != 9)
            throw new InvalidOperationException("Expected nine native backpack page buttons.");

        for (int i = 0; i < categoryButtons.Length; i++)
        {
            Category target = (Category)i;
            categoryButtons[i].Controller.OnPress += (_, _) => Browse(target);
        }

        for (int i = 0; i < cells.Length; i++)
        {
            ResultCell cell = cells[i];
            cell.Button.Controller.OnPress += (_, _) => Select(cell.Entry);
        }

        foreach (XUiC_SimpleButton button in pageButtons)
            button.OnPressed += (_, _) => ExitCategory();
        tabs.OnTabChanged += (_, _) => ExitCategory();

        previous.OnPressed += (_, _) => ChangePage(-1);
        next.OnPressed += (_, _) => ChangePage(1);
        locate.OnPressed += (_, _) => Locate();
    }

    public void Open()
    {
        Close();
        open = true;
        categoryRail.IsVisible = true;
        nativeActions.FilterCategories = false;
        nativeCategoryButton.IsVisible = false;
    }

    public void Close()
    {
        open = false;
        ExitCategory();
        categoryRail.IsVisible = false;
    }

    public void Update()
    {
        if (!open || !category.HasValue)
            return;

        string query = (search.Text ?? string.Empty).Trim();
        if (inventoryDirty || !string.Equals(appliedSearch, query, StringComparison.Ordinal))
            Refresh(query);
    }

    private void Browse(Category target)
    {
        if (!open || HoldingItem())
            return;

        if (!category.HasValue)
        {
            playerInventory = window.xui.PlayerInventory;
            if (playerInventory == null)
                return;

            playerInventory.OnBackpackItemsChanged += OnInventoryChanged;
            inventoryDirty = true;
            search.Text = string.Empty;
            nativeActions.UserLockMode = false;
            nativeActions.ViewComponent.IsVisible = false;
            nativePages.IsVisible = false;
            searchBar.IsVisible = true;
            resultsPanel.IsVisible = true;
        }

        if (category == target)
            return;

        ClearPreview();
        page = 0;
        category = target;
        Refresh((search.Text ?? string.Empty).Trim());
    }

    private void ExitCategory()
    {
        if (!category.HasValue)
            return;

        if (playerInventory != null)
            playerInventory.OnBackpackItemsChanged -= OnInventoryChanged;

        playerInventory = null;
        ClearPreview();
        category = null;
        inventory.Clear();
        matches.Clear();
        foreach (XUiV_Button button in categoryButtons)
            button.Selected = false;

        search.SetSelected(false, false);
        searchBar.IsVisible = false;
        resultsPanel.IsVisible = false;
        nativePages.IsVisible = true;
        nativeActions.ViewComponent.IsVisible = true;
    }

    private void OnInventoryChanged() => inventoryDirty = true;

    private void Refresh(string query)
    {
        if (inventoryDirty)
        {
            inventoryDirty = false;
            inventory.Clear();
            ItemStack[] stacks = playerInventory.GetBackpackItemStacks();
            for (int slot = 0; slot < stacks.Length; slot++)
            {
                ItemStack stack = stacks[slot];
                if (stack != null && !stack.IsEmpty())
                    inventory.Add(new InventoryEntry(slot, stack));
            }
        }

        if (!string.Equals(appliedSearch, query, StringComparison.Ordinal))
            page = 0;
        appliedSearch = query;

        matches.Clear();
        foreach (InventoryEntry entry in inventory)
        {
            if (entry.Category == category && entry.Matches(query))
                matches.Add(entry);
        }

        if (selected != null)
        {
            InventoryEntry current = matches.Find(entry => entry.Slot == selected.Slot && entry.SameItem(selected.Stack));
            if (current == null)
                ClearPreview();
            else if (current.Stack.count != selected.Stack.count)
                Select(current);
        }

        page = Math.Min(page, PageCount - 1);
        Draw();
    }

    private int PageCount => Math.Max(1, (matches.Count + ResultsPerPage - 1) / ResultsPerPage);

    private void ChangePage(int delta)
    {
        if (!category.HasValue)
            return;
        page = Math.Max(0, Math.Min(PageCount - 1, page + delta));
        Draw();
    }

    private void Draw()
    {
        for (int i = 0; i < cells.Length; i++)
        {
            int index = page * ResultsPerPage + i;
            InventoryEntry entry = index < matches.Count ? matches[index] : null;
            cells[i].Draw(entry, selected?.Slot);
        }

        for (int i = 0; i < categoryButtons.Length; i++)
            categoryButtons[i].Selected = (Category)i == category;

        categoryName.Text = Localize(CategoryKeys[(int)category.Value]);
        resultPage.Text = Format("flBagResultPage", page + 1, PageCount, matches.Count);
        empty.IsVisible = matches.Count == 0;
        previous.Enabled = page > 0;
        next.Enabled = page + 1 < PageCount;
        locate.Enabled = selected != null;
        selectionSource.Text = selected == null ? string.Empty : Format("flBagSourceSlot", selected.Page + 1, selected.Slot + 1);
    }

    private void Select(InventoryEntry entry)
    {
        if (!category.HasValue || entry == null || HoldingItem())
            return;

        XUiC_ItemStack slot = FindLiveSlot(entry);
        if (slot == null)
        {
            inventoryDirty = true;
            return;
        }

        selected = entry;
        previewWindow = slot.InfoWindow ?? window.xui.GetChildByType<XUiC_ItemInfoWindow>();
        if (previewWindow != null)
        {
            previewWindow.ClearSelectedStacks();
            previewWindow.makeVisible(true);
            // A snapshot with no action context is a read-only inspection.
            previewWindow.SetInfo(entry.Stack, null, XUiC_ItemActionList.ItemActionListTypes.None);
            previewStack = previewWindow.itemStack;
        }

        Draw();
    }

    private void ClearPreview()
    {
        if (previewWindow != null && ReferenceEquals(previewWindow.itemStack, previewStack))
            previewWindow.ShowEmptyInfo();
        previewWindow = null;
        previewStack = null;
        selected = null;
    }

    private void Locate()
    {
        if (!category.HasValue || selected == null || HoldingItem())
            return;

        InventoryEntry target = selected;
        XUiC_ItemStack slot = FindLiveSlot(target);
        if (slot == null)
        {
            ClearPreview();
            inventoryDirty = true;
            Refresh(appliedSearch);
            return;
        }

        ExitCategory();
        nativeActions.FilterCategories = false;
        nativeActions.FilterTextSelected = false;
        nativeActions.FilterText = string.Empty;
        tabs.SelectTabByName((target.Page + 1).ToString(CultureInfo.InvariantCulture), false);
        slot.MatchesSearch = true;
        slot.HandleItemInspect();
        slot.RefreshBindings();
    }

    private XUiC_ItemStack FindLiveSlot(InventoryEntry entry)
    {
        XUiC_ItemStack[] slots = backpack.GetItemStackControllers();
        if (entry.Slot >= slots.Length)
            return null;

        XUiC_ItemStack slot = slots[entry.Slot];
        return slot != null && slot.SlotNumber == entry.Slot && entry.SameItem(slot.ItemStack) ? slot : null;
    }

    private bool HoldingItem() => window.xui.DragAndDropWindow?.CurrentStack?.IsEmpty() == false;

    private static string Localize(string key) => Localization.Get(key, false, null);

    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, Localize(key), args);

    private static T Require<T>(XUiController root, string id) where T : XUiController =>
        root.GetChildById(id) as T ?? throw new InvalidOperationException("Missing backpack controller " + id);

    private static T RequireView<T>(XUiController root, string id) where T : XUiView =>
        root.GetChildById(id)?.ViewComponent as T ?? throw new InvalidOperationException("Missing backpack view " + id);

    private sealed class InventoryEntry
    {
        public int Slot { get; }
        public int Page => Slot / SlotsPerPage;
        public ItemStack Stack { get; }
        public Category Category { get; }
        public string Name { get; }
        public string ItemId { get; }
        public string Icon { get; }
        public Color Tint { get; }

        public InventoryEntry(int slot, ItemStack stack)
        {
            Slot = slot;
            Stack = stack;
            ItemClass item = stack.itemValue.ItemClassOrMissing;
            Category = ItemCategories.For(item);
            ItemId = item?.GetItemName() ?? string.Empty;
            Name = item?.GetLocalizedItemName() ?? ItemId;
            Icon = item?.GetIconName() ?? string.Empty;
            Tint = item?.GetIconTint(stack.itemValue) ?? Color.white;
        }

        public bool SameItem(ItemStack stack) => stack != null && !stack.IsEmpty() && Stack.itemValue.Equals(stack.itemValue);

        public bool Matches(string query) =>
            Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
            ItemId.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private sealed class ResultCell
    {
        private readonly XUiView view;
        private readonly XUiV_Sprite icon;
        private readonly XUiV_Label count;
        private readonly XUiV_Label source;
        public XUiV_Button Button { get; }
        public InventoryEntry Entry { get; private set; }

        public ResultCell(XUiController root)
        {
            view = root.ViewComponent;
            Button = RequireView<XUiV_Button>(root, "flResultButton");
            icon = RequireView<XUiV_Sprite>(root, "flResultIcon");
            count = RequireView<XUiV_Label>(root, "flResultCount");
            source = RequireView<XUiV_Label>(root, "flResultSource");
        }

        public void Draw(InventoryEntry entry, int? selectedSlot)
        {
            Entry = entry;
            view.IsVisible = entry != null;
            if (entry == null)
                return;

            Button.Selected = entry.Slot == selectedSlot;
            Button.ToolTip = entry.Name;
            icon.SpriteName = entry.Icon;
            icon.Color = entry.Tint;
            count.Text = entry.Stack.count.ToString(CultureInfo.CurrentCulture);
            source.Text = Format("flBagSourcePage", entry.Page + 1);
        }
    }
}
