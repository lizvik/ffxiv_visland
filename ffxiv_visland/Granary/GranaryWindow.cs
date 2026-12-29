using Dalamud.Bindings.ImGui;
using visland.Helpers;
using Dalamud.Interface.Utility.Raii;
using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace visland.Granary;

unsafe class GranaryWindow : UIAttachedWindow {
    private readonly GranaryConfig _config;
    private readonly GranaryDebug _debug;

    public GranaryWindow() : base(Localization.GetLabel(LocalizationKeys.Windows.GranaryTitle, "Granary Automation"), "MJIGatheringHouse", new(400, 600)) {
        _config = Service.Config.Get<GranaryConfig>();
        _debug = new();
    }

    public override void PreOpenCheck() {
        base.PreOpenCheck();
        var agent = AgentMJIGatheringHouse.Instance();
        IsOpen &= agent != null && agent->Data != null && agent->Data->Initialized && agent->GranariesState != null;
    }

    public override void Draw() {
        WindowName = Localization.GetLabel(LocalizationKeys.Windows.GranaryTitle, "Granary Automation");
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

    public override void OnOpen() {
        uint reassignMask = 0;
        for (var i = 0; i < 2; ++i) {
            var collected = TryAutoCollect(i);
            if (_config.Reassign != GranaryConfig.UpdateStrategy.Manual && collected) {
                var state = GranaryUtils.GetGranaryState(i);
                if (state != null && state->RemainingDays < 7)
                    reassignMask |= 1u << i;
            }
        }

        if (reassignMask != 0)
            ReassignImpl(reassignMask);
    }

    private unsafe void DrawMain() {
        if (UICombo.Enum(Localization.GetLabel(LocalizationKeys.Common.AutoCollect, "Auto Collect"), ref _config.Collect))
            _config.NotifyModified();
        if (UICombo.Enum(Localization.GetLabel(LocalizationKeys.Granary.AutoReassign, "Auto Reassign"), ref _config.Reassign))
            _config.NotifyModified();
        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Common.Apply, "Apply!")))
            ForceReassign();

        ImGui.Separator();
        DrawTable();
    }

    private void DrawTable() {
        CollectResult[] collectStates = [GranaryUtils.CalculateGranaryCollectionState(0), GranaryUtils.CalculateGranaryCollectionState(1)];

        using var table = ImRaii.Table("table", 3);
        if (table) {
            ImGui.TableSetupColumn(Localization.GetLabel(LocalizationKeys.Granary.Expedition, "Expedition"));
            ImGui.TableSetupColumn(Localization.GetLabel(LocalizationKeys.Granary.Granary1, "Granary 1"), ImGuiTableColumnFlags.WidthFixed, 100);
            ImGui.TableSetupColumn(Localization.GetLabel(LocalizationKeys.Granary.Granary2, "Granary 2"), ImGuiTableColumnFlags.WidthFixed, 100);
            ImGui.TableHeadersRow();

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            for (var i = 0; i < 2; ++i) {
                ImGui.TableNextColumn();
                using (ImRaii.Disabled(collectStates[i] is CollectResult.NothingToCollect or CollectResult.EverythingCapped))
                    if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Common.Collect, "Collect") + $"_{i}"))
                        GranaryUtils.Collect(i);
            }

            var agent = AgentMJIGatheringHouse.Instance();
            for (var e = agent->Data->Expeditions.First; e != agent->Data->Expeditions.Last; ++e) {
                if (!agent->IsExpeditionUnlocked(e))
                    continue;

                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{e->Name} ({Utils.NumItems(e->RareItemId)}/999)");

                for (var i = 0; i < 2; ++i) {
                    ImGui.TableNextColumn();
                    var state = GranaryUtils.GetGranaryState(i);
                    if (state == null) continue;
                    var curDest = state->ActiveExpeditionId;
                    var curDays = state->RemainingDays;
                    var maxDays = (byte)Math.Min(7, curDays + GranaryUtils.MaxDays());
                    using (ImRaii.Disabled(collectStates[i] != CollectResult.NothingToCollect || maxDays == 0 || (curDest == e->ExpeditionId && curDays == maxDays)))
                        if (ImGui.Button(Localization.GetLabel(curDest == e->ExpeditionId ? LocalizationKeys.Granary.Max : LocalizationKeys.Granary.Reassign, curDest == e->ExpeditionId ? "Max" : "Reassign") + $"_{i}_{e->ExpeditionId}"))
                            GranaryUtils.SelectExpedition((byte)i, e->ExpeditionId, maxDays);
                }
            }
        }
    }

    private bool TryAutoCollect(int i) {
        switch (GranaryUtils.CalculateGranaryCollectionState(i)) {
            case CollectResult.NothingToCollect:
                return true;
            case CollectResult.CanCollectSafely:
                if (_config.Collect != CollectStrategy.Manual) {
                    GranaryUtils.Collect(i);
                    return true;
                }
                break;
            case CollectResult.CanCollectWithOvercap:
                if (_config.Collect == CollectStrategy.FullAuto) {
                    GranaryUtils.Collect(i);
                    return true;
                }
                break;
        }
        return false;
    }

    private void ForceReassign() {
        uint reassignMask = 0;
        for (var i = 0; i < 2; ++i)
            if (GranaryUtils.CalculateGranaryCollectionState(i) == CollectResult.NothingToCollect)
                reassignMask |= 1u << i;
        ReassignImpl(reassignMask);
    }

    private void ReassignImpl(uint allowedMask) {
        var agent = AgentMJIGatheringHouse.Instance();
        var state0 = GranaryUtils.GetGranaryState(0);
        var state1 = GranaryUtils.GetGranaryState(1);
        if (agent == null || agent->Data == null || state0 == null || state1 == null)
            return;

        byte[] currentDestinations = [state0->ActiveExpeditionId, state1->ActiveExpeditionId];
        byte[] newDestinations = [currentDestinations[0], currentDestinations[1]];
        if (_config.Reassign is GranaryConfig.UpdateStrategy.BestDifferent or GranaryConfig.UpdateStrategy.BestSame) {
            List<(byte id, int count)> destinations = [];
            for (var e = agent->Data->Expeditions.First; e != agent->Data->Expeditions.Last; ++e)
                if (agent->IsExpeditionUnlocked(e))
                    destinations.Add((e->ExpeditionId, Utils.NumItems(e->RareItemId)));
            destinations.SortBy(e => e.count);

            if (destinations.Count > 0) {
                newDestinations[0] = destinations[0].id;
                newDestinations[1] = destinations.Count > 1 && _config.Reassign == GranaryConfig.UpdateStrategy.BestDifferent ? destinations[1].id : destinations[0].id;
                if (newDestinations[0] == currentDestinations[1] || newDestinations[1] == currentDestinations[0])
                    Utils.Swap(ref newDestinations[0], ref newDestinations[1]); // don't reassign needlessly
            }
        }

        var remainingBudgetDays = GranaryUtils.MaxDays();
        for (var i = 0; i < 2; ++i) {
            if ((allowedMask & (1u << i)) == 0)
                continue; // this granary can't be reassigned
            var state = GranaryUtils.GetGranaryState(i);
            if (state == null || newDestinations[i] == 0)
                continue;
            var curDays = state->RemainingDays;
            var newDays = (byte)Math.Min(7, curDays + remainingBudgetDays);
            if (newDays == 0 || (currentDestinations[i] == newDestinations[i] && curDays == newDays))
                continue; // this is the best already or cannot afford any days
            var addedDays = Math.Max(0, newDays - curDays);
            GranaryUtils.SelectExpedition((byte)i, newDestinations[i], newDays);
            remainingBudgetDays = Math.Max(0, remainingBudgetDays - addedDays);
        }
    }
}
