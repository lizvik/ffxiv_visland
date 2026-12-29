using FFXIVClientStructs.FFXIV.Client.UI;

namespace visland.Gathering;

public unsafe class OverrideAFK {
    public static void ResetTimers() {
        var ui = UIModule.Instance();
        if (ui == null) return;
        var module = ui->GetInputTimerModule();
        if (module == null) return;
        module->AfkTimer = 0;
        module->ContentInputTimer = 0;
        module->InputTimer = 0;
        //module->Unk1C = 0;
    }
}
