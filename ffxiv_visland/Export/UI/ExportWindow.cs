using Dalamud.Interface.Utility.Raii;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Dalamud.Bindings.ImGui;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using visland.Helpers;

namespace visland.Export;

unsafe class ExportWindow : UIAttachedWindow {
    private readonly ExportConfig _config;
    private readonly ExportDebug _debug = new();
    private readonly EzThrottler<string> _exportThrottle = new(); // export seems to close & reopen window?..

    public ExportWindow() : base(Localization.GetLabel(LocalizationKeys.Windows.ExportTitle, "Exports Automation"), "MJIDisposeShop", new(400, 600)) {
        _config = Service.Config.Get<ExportConfig>();
    }

    public override void PreOpenCheck() {
        base.PreOpenCheck();
        var agent = AgentMJIDisposeShop.Instance();
        IsOpen &= agent != null && agent->Data != null && agent->Data->DataInitialized;
    }

    public override void OnOpen() {
        if (_config.AutoSell && _exportThrottle.Throttle("export", 2000))
            AutoExport();
    }

    public override void Draw() {
        WindowName = Localization.GetLabel(LocalizationKeys.Windows.ExportTitle, "Exports Automation");
        using var tabs = ImRaii.TabBar("Tabs");
        if (tabs) {
            using (var tab = ImRaii.TabItem(Localization.GetLabel(LocalizationKeys.Common.Main, "Main")))
                if (tab)
                    DrawMain();
            using (var tab = ImRaii.TabItem(Localization.GetLabel(LocalizationKeys.Common.Debug, "Debug")))
                if (tab)
                    _debug.Draw();
        }
    }

    private void DrawMain() {
        if (ImGui.Checkbox(Localization.GetLabel(LocalizationKeys.Export.AutoExport, "Auto Export"), ref _config.AutoSell))
            _config.NotifyModified();
        ImGui.PushItemWidth(150);
        if (ImGui.SliderInt(Localization.GetLabel(LocalizationKeys.Export.SellNormalAbove, "Sell normal above"), ref _config.NormalLimit, 0, 999))
            _config.NotifyModified();
        if (ImGui.SliderInt(Localization.GetLabel(LocalizationKeys.Export.SellGranaryAbove, "Sell granary above"), ref _config.GranaryLimit, 0, 999))
            _config.NotifyModified();
        if (ImGui.SliderInt(Localization.GetLabel(LocalizationKeys.Export.SellFarmAbove, "Sell farm above"), ref _config.FarmLimit, 0, 999))
            _config.NotifyModified();
        if (ImGui.SliderInt(Localization.GetLabel(LocalizationKeys.Export.SellPastureAbove, "Sell pasture above"), ref _config.PastureLimit, 0, 999))
            _config.NotifyModified();
        ImGui.PopItemWidth();

        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Export.SellEverythingAboveConfiguredLimits, "Sell everything above configured limits")))
            AutoExport();
    }

    private void AutoExport() {
        try {
            var agent = AgentMJIDisposeShop.Instance();
            if (agent == null || agent->Data == null)
                return;
            var data = agent->Data;
            int seafarerCowries = data->CurrencyCounts[0], islanderCowries = data->CurrencyCounts[1];
            AutoExportCategory(0, Math.Clamp(_config.NormalLimit, 0, 999), ref seafarerCowries, ref islanderCowries);
            AutoExportCategory(1, Math.Clamp(_config.GranaryLimit, 0, 999), ref seafarerCowries, ref islanderCowries);
            AutoExportCategory(2, Math.Clamp(_config.FarmLimit, 0, 999), ref seafarerCowries, ref islanderCowries);
            AutoExportCategory(3, Math.Clamp(_config.PastureLimit, 0, 999), ref seafarerCowries, ref islanderCowries);
        }
        catch (Exception ex) {
            Service.Log.Error($"Error: {ex}");
            Service.ChatGui.PrintError($"Auto export error: {ex.Message}");
        }
    }

    private void AutoExportCategory(int category, int limit, ref int seafarerCowries, ref int islanderCowries) {
        if (limit >= 999)
            return;
        var agent = AgentMJIDisposeShop.Instance();
        if (agent == null || agent->Data == null)
            return;
        var data = agent->Data;
        List<AtkValue> args =
        [
            new() { Type = AtkValueType.UInt },
            new() { Type = AtkValueType.UInt, Int = limit }
        ];
        var numItems = 0;
        foreach (var item in data->PerCategoryItems[category].AsSpan()) {
            if (item.Value == null)
                continue;
            var count = Utils.NumItems(item.Value->ItemId);
            if (count <= limit)
                continue;

            var export = count - limit;
            var value = item.Value->CowriesPerItem * export;
            if (item.Value->UseIslanderCowries) {
                islanderCowries += value;
                if (islanderCowries > data->CurrencyStackSizes[1])
                    throw new Exception($"Islander cowries would overcap");
            }
            else {
                seafarerCowries += value;
                if (seafarerCowries > data->CurrencyStackSizes[0])
                    throw new Exception($"Seafarer cowries would overcap");
            }

            args.Add(new() { Type = AtkValueType.UInt, UInt = item.Value->ShopItemRowId });
            args.Add(new() { Type = AtkValueType.UInt, Int = export });
            if (++numItems > 64)
                throw new Exception($"Too many items to export, please report this as a bug!");
        }
        if (numItems == 0)
            return;

        var argsSpan = CollectionsMarshal.AsSpan(args);
        argsSpan[0].Int = numItems;

        Service.Log.Info($"Exporting {numItems} items above {limit} limit...");
        var listener = *(AgentInterface**)((nint)agent + 0x18);
        if (listener != null)
            Utils.SynthesizeEvent(listener, 0, argsSpan);
    }
}
