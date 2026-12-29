using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using System.Runtime.CompilerServices;
using System.Collections.Generic;
using visland.Helpers;

namespace visland.Granary;

public static unsafe class GranaryUtils {
    public static MJIGranariesState* State() {
        var agent = AgentMJIGatheringHouse.Instance();
        return agent != null ? agent->GranariesState : null;
    }

    public static MJIGranaryState* GetGranaryState(int index) {
        var state = State();
        if (state == null || index < 0 || index >= state->Granary.Length)
            return null;
        return (MJIGranaryState*)Unsafe.AsPointer(ref state->Granary[index]);
    }

    public static void Collect(int index) {
        var state = State();
        if (state != null) {
            Service.Log.Info($"Gathering from granary {index}");
            state->CollectResources((byte)index);
        }
    }

    // note: make sure to check that expedition is unlocked before calling this
    public static void SelectExpedition(byte granaryIndex, byte expeditionId, byte numDays) {
        var gstate = GetGranaryState(granaryIndex);
        if (gstate == null || expeditionId == 0 || numDays == 0)
            return;

        Service.Log.Info($"Selecting expedition {expeditionId} for {numDays} days at granary {granaryIndex}");
        // set current agent fields to emulate user interactions, so that messages are correct
        var confirm = CalculateConfirmation(gstate->ActiveExpeditionId, gstate->RemainingDays, expeditionId, numDays);
        if (confirm == AgentMJIGatheringHouse.Confirmation.None) {
            Service.Log.Info($"=> nothing to do, this is already active");
        }
        else if (numDays - gstate->RemainingDays > MaxDays()) {
            Service.Log.Info($"=> not enough cowries");
        }
        else {
            var agent = AgentMJIGatheringHouse.Instance();
            if (agent == null || agent->Data == null || agent->GranariesState == null)
                return;
            string? expeditionName = null;
            for (var e = agent->Data->Expeditions.First; e != agent->Data->Expeditions.Last; ++e) {
                if (e->ExpeditionId == expeditionId) {
                    expeditionName = e->Name.ToString();
                    break;
                }
            }
            if (expeditionName == null) {
                Service.Log.Warning($"=> unknown expedition id {expeditionId}");
                return;
            }
            agent->CurGranaryIndex = granaryIndex;
            agent->CurActiveExpeditionId = gstate->ActiveExpeditionId;
            agent->CurActiveDays = gstate->RemainingDays;
            agent->CurHoveredExpeditionId = agent->CurSelectedExpeditionId = expeditionId;
            agent->CurSelectedDays = numDays;
            agent->CurExpeditionName.SetString(expeditionName);
            agent->ConfirmType = confirm;
            agent->GranariesState->SelectExpeditionCommit(granaryIndex, expeditionId, numDays);
        }
    }

    public static CollectResult CalculateGranaryCollectionState(int index) {
        var gstate = GetGranaryState(index);
        if (gstate == null)
            return CollectResult.NothingToCollect;

        var resources = new List<(int inventory, int amount)>();
        if (gstate->RareResourceCount > 0)
            resources.Add((ResourceInventory(gstate->RareResourcePouchId), gstate->RareResourceCount));
        for (var i = 0; i < gstate->NormalResourceCounts.Length; ++i)
            if (gstate->NormalResourceCounts[i] > 0)
                resources.Add((ResourceInventory(gstate->NormalResourcePouchIds[i]), gstate->NormalResourceCounts[i]));
        return CollectionCapacity.Classify(resources);
    }

    public static AgentMJIGatheringHouse.Confirmation CalculateConfirmation(byte curExpedition, byte curDays, byte newExpedition, byte newDays)
        => curExpedition == newExpedition && curDays >= newDays ? AgentMJIGatheringHouse.Confirmation.None
            : curExpedition == 0 && curDays == 0 ? AgentMJIGatheringHouse.Confirmation.Start
            : curExpedition != newExpedition && curDays < newDays ? AgentMJIGatheringHouse.Confirmation.ChangeExtend
            : curExpedition != newExpedition ? AgentMJIGatheringHouse.Confirmation.Change : AgentMJIGatheringHouse.Confirmation.Extend;

    public static int MaxDays() => Utils.NumCowries() / 50;

    private static int ResourceInventory(uint pouchId) => MJIItemPouch.GetRow(pouchId) is { } pouch ? Utils.NumItems(pouch.Item.RowId) : 0;
}
