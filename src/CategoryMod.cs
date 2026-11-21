using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

public sealed class BackpackCategoriesMod : IModApi
{
    public void InitMod(Mod mod)
    {
        new Harmony("fl.backpack960.categories").PatchAll(typeof(BackpackCategoriesMod).Assembly);
    }
}

[HarmonyPatch(typeof(XUiC_BackpackWindow))]
internal static class BackpackWindowPatch
{
    private static readonly ConditionalWeakTable<XUiC_BackpackWindow, CategoryView> Views =
        new ConditionalWeakTable<XUiC_BackpackWindow, CategoryView>();

    [HarmonyPostfix, HarmonyPatch(nameof(XUiC_BackpackWindow.OnOpen))]
    private static void Open(XUiC_BackpackWindow __instance)
    {
        if (__instance.GetChildById("flCategoryRail") == null)
            return;

        try
        {
            Views.GetValue(__instance, window => new CategoryView(window)).Open();
        }
        catch (Exception error)
        {
            Debug.LogError("[FL-bb-960] Could not open backpack categories: " + error);
        }
    }

    [HarmonyPostfix, HarmonyPatch(nameof(XUiC_BackpackWindow.Update))]
    private static void Update(XUiC_BackpackWindow __instance)
    {
        if (Views.TryGetValue(__instance, out CategoryView view))
            view.Update();
    }

    [HarmonyPrefix, HarmonyPatch(nameof(XUiC_BackpackWindow.OnClose))]
    private static void Close(XUiC_BackpackWindow __instance)
    {
        if (Views.TryGetValue(__instance, out CategoryView view))
            view.Close();
    }
}

internal enum Category { Weapons, Ammo, Tools, Medical, Food, Materials, Building, Other }

internal static class ItemCategories
{
    private static readonly Dictionary<string, Category> Groups = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase)
    {
        ["Ammo"] = Category.Ammo,
        ["Medical"] = Category.Medical, ["CFMedical"] = Category.Medical, ["TCMedical"] = Category.Medical,
        ["Food/Cooking"] = Category.Food, ["CFFood/Cooking"] = Category.Food, ["CFDrink/Cooking"] = Category.Food,
        ["Tools/Traps"] = Category.Tools,
        ["Melee Weapons"] = Category.Weapons, ["Ranged Weapons"] = Category.Weapons,
        ["Ammo/Weapons"] = Category.Weapons, ["Robotics"] = Category.Weapons,
        ["Resources"] = Category.Materials, ["Chemicals"] = Category.Materials,
        ["Building"] = Category.Building, ["advBuilding"] = Category.Building, ["Decor/Miscellaneous"] = Category.Building
    };

    // Ammo wins over the broad Ranged Weapons group used by some vanilla ammunition.
    private static readonly Category[] Priority =
    {
        Category.Ammo, Category.Medical, Category.Food, Category.Tools, Category.Weapons,
        Category.Materials, Category.Building
    };

    public static Category For(ItemClass item)
    {
        if (item == null)
            return Category.Other;

        Category category = FromGroups(item.Groups);
        if (category != Category.Other || !item.IsBlock())
            return category;

        return FromGroups(item.GetBlock()?.GroupNames);
    }

    private static Category FromGroups(string[] groups)
    {
        if (groups == null)
            return Category.Other;

        foreach (Category category in Priority)
        {
            foreach (string group in groups)
            {
                if (group != null && Groups.TryGetValue(group.Trim(), out Category match) && match == category)
                    return category;
            }
        }

        return Category.Other;
    }
}
