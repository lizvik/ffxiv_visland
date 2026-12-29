using ECommons.ImGuiMethods;
using Dalamud.Game;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Bindings.ImGui;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using visland.Helpers;

namespace visland.Workshop;

public unsafe class WorkshopOCImport {
    public WorkshopSolver.Recs Recommendations = new();

    private readonly WorkshopConfig _config;
    private readonly WorkshopSeasonDB _seasonDB;
    private readonly ExcelSheet<MJICraftworksObject> _craftSheet;
    private readonly Dictionary<uint, string> _botNames;
    private readonly ClipboardParser _parser;
    private readonly ScheduleApplier _applier = new();
    private readonly FavourReader _favourReader;
    private int _loadedSeason;
    private bool _loadedNextWeek;

    public WorkshopOCImport() {
        _config = Service.Config.Get<WorkshopConfig>();
        _seasonDB = new WorkshopSeasonDB();
        _craftSheet = MJICraftworksObject.Get();
        _botNames = _craftSheet.ToDictionary(r => r.RowId, r => Item.GetRow(r.Item.RowId) is { } item
            ? OSCHandler.OfficialNameToBotName(item.WithLanguage(ClientLanguage.English).Name.ExtractText()) : string.Empty);
        _parser = new(_craftSheet, _botNames);
        _favourReader = new(_botNames);
    }

    public void Draw() {
        using var globalDisable = ImRaii.Disabled(Service.TaskManager.IsBusy);

        var thisSeason = _seasonDB.CurrentSeason(false);
        var nextSeason = _seasonDB.CurrentSeason(true);
        ImGui.TextUnformatted($"Archive seasons {_seasonDB.RangeStart}-{_seasonDB.RangeEnd} (cycle {_seasonDB.CycleLength})");
        ImGui.TextUnformatted($"This week → Season {thisSeason}" + (_seasonDB.TryGet(thisSeason, out var cur) ? $" ({cur.Date})" : " (missing)"));
        ImGui.TextUnformatted($"Next week → Season {nextSeason}" + (_seasonDB.TryGet(nextSeason, out var nxt) ? $" ({nxt.Date})" : " (missing)"));

        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Workshop.LoadThisWeek, "Load This Week")))
            LoadSeasonRecs(false);
        ImGui.SameLine();
        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Workshop.LoadNextWeek, "Load Next Week")))
            LoadSeasonRecs(true);
        ImGuiEx.HelpMarker(Localization.GetText(LocalizationKeys.Workshop.LoadArchiveHelp));

        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Workshop.ImportRecommendationsFromClipboard, "Import Recommendations From Clipboard")))
            ImportRecsFromClipboard(false);
        ImGuiEx.HelpMarker(Localization.GetText(LocalizationKeys.Workshop.ClipboardImportHelp));

        if (Recommendations.Empty)
            return;

        if (_loadedSeason != 0)
            ImGui.TextUnformatted($"Loaded season {_loadedSeason}" + (_loadedNextWeek ? " (next week)" : " (this week)"));

        ImGui.Separator();

        if (_config.UseFavourSolver) {
            ImGui.TextUnformatted(Localization.GetText(LocalizationKeys.Workshop.AdvancedFavourOverrides));
            ImGuiEx.HelpMarker(Localization.GetText(LocalizationKeys.Workshop.ManualOverrideHelp));

            ImGuiEx.TextV(Localization.GetText(LocalizationKeys.Workshop.Override4thWorkshopWithFavours));
            ImGui.SameLine();
            if (ImGui.Button($"This Week##4th"))
                OverrideSideRecsLastWorkshopSolver(false);
            ImGui.SameLine();
            if (ImGui.Button($"Next Week##4th"))
                OverrideSideRecsLastWorkshopSolver(true);

            ImGuiEx.TextV(Localization.GetText(LocalizationKeys.Workshop.OverrideClosestWorkshopsWithFavours));
            ImGui.SameLine();
            if (ImGui.Button($"This Week##asap"))
                OverrideSideRecsAsapSolver(false);
            ImGui.SameLine();
            if (ImGui.Button($"Next Week##asap"))
                OverrideSideRecsAsapSolver(true);

            if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Workshop.Override4thWorkshopFromClipboard, "Override 4th workshop from clipboard")))
                OverrideSideRecsLastWorkshopClipboard();
            if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Workshop.OverrideClosestWorkshopsFromClipboard, "Override closest workshops from clipboard")))
                OverrideSideRecsAsapClipboard();

            if (ImGuiEx.IconButtonWithText(Dalamud.Interface.FontAwesomeIcon.Clipboard, "Copy /favors (this week)")) {
                try {
                    ImGui.SetClipboardText(_favourReader.CreateFavourRequestCommand(false));
                }
                catch (Exception ex) {
                    ReportError(ex.Message);
                }
            }
            ImGui.SameLine();
            if (ImGuiEx.IconButtonWithText(Dalamud.Interface.FontAwesomeIcon.Clipboard, "Copy /favors (next week)")) {
                try {
                    ImGui.SetClipboardText(_favourReader.CreateFavourRequestCommand(true));
                }
                catch (Exception ex) {
                    ReportError(ex.Message);
                }
            }

            ImGui.Separator();
        }

        ImGuiEx.TextV(Localization.GetText(LocalizationKeys.Workshop.SetSchedule));
        ImGui.SameLine();
        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Common.ThisWeek, "This Week")))
            ApplyRecommendations(false);
        ImGui.SameLine();
        if (ImGui.Button(Localization.GetLabel(LocalizationKeys.Common.NextWeek, "Next Week")))
            ApplyRecommendations(true);
        ImGui.SameLine();
        var ignoreFourth = _applier.IgnoreFourthWorkshop;
        if (ImGui.Checkbox(Localization.GetLabel(LocalizationKeys.Workshop.Ignore4thWorkshop, "Ignore 4th Workshop"), ref ignoreFourth))
            _applier.IgnoreFourthWorkshop = ignoreFourth;
        ImGui.Separator();

        DrawCycleRecommendations();
    }

    public void ImportRecsFromClipboard(bool silent) {
        try {
            var agent = AgentMJICraftSchedule.Instance();
            if (agent == null || agent->Data == null)
                throw new InvalidOperationException("Workshop schedule data is not available.");
            var parsed = _parser.ParseRecs(ImGui.GetClipboardText(), agent->Data->CycleInProgress);
            Recommendations = RecalculateUnlockedRecipes(parsed, notify: !silent);
            _loadedSeason = 0;
            _loadedNextWeek = false;
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}", silent);
        }
    }

    public void LoadSeasonRecs(bool nextWeek, bool silent = false) {
        try {
            if (_config.FavourMode == FavourMode.None) {
                ApplySeason(nextWeek, null);
                return;
            }

            _favourReader.EnsureDemandFavoursAvailable(Service.TaskManager);
            Service.TaskManager.Enqueue(() => {
                try {
                    ApplySeason(nextWeek, _favourReader.ReadFavourState(nextWeek, includeScheduled: false));
                }
                catch (Exception ex) {
                    ReportError($"Error: {ex.Message}", silent);
                }
                return true;
            });
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}", silent);
        }
    }

    private void ApplySeason(bool nextWeek, WorkshopSolver.FavourState? favours) {
        var season = _seasonDB.CurrentSeason(nextWeek);
        var baseRecs = RecalculateUnlockedRecipes(_seasonDB.BuildRecs(season), nextWeek);
        var agent = AgentMJICraftSchedule.Instance();
        if (agent == null || agent->Data == null)
            throw new InvalidOperationException("Workshop schedule data is not available.");
        Recommendations = favours == null || _config.FavourMode == FavourMode.None
            ? baseRecs
            : FavourIntegration.Apply(baseRecs, _config.FavourMode, favours.Value, _craftSheet, _seasonDB.RestCycles(season),
                nextWeek ? 0 : agent->Data->CycleInProgress + 1, nextWeek ? 0 : agent->Data->HourSinceCycleStart, nextWeek);
        _loadedSeason = season;
        _loadedNextWeek = nextWeek;
        Service.Log.Info($"Loaded workshop season {season} (favour mode {_config.FavourMode})");
    }

    private void DrawCycleRecommendations() {
        var tableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.NoKeepColumnsVisible;
        var maxWorkshops = WorkshopUtils.GetMaxWorkshops();

        using var scrollSection = ImRaii.Child("ScrollableSection");
        foreach ((var c, var r) in Recommendations.Enumerate()) {
            ImGuiEx.TextV($"Cycle {c}:");
            ImGui.SameLine();
            if (ImGui.Button($"Set on Active Cycle##{c}")) {
                try {
                    _applier.ApplyRecommendationToCurrentCycle(r);
                }
                catch (Exception ex) {
                    ReportError($"Error: {ex.Message}");
                }
            }

            var workshops = r.Enumerate(maxWorkshops, _applier.IgnoreFourthWorkshop).ToArray();
            if (workshops.Length == 0) continue;
            using var outerTable = ImRaii.Table($"table_{c}", workshops.Length, tableFlags);
            if (outerTable) {
                for (var i = 0; i < workshops.Length; ++i)
                    ImGui.TableSetupColumn($"Workshop {workshops[i].workshop + 1}");
                ImGui.TableHeadersRow();

                ImGui.TableNextRow();
                for (var i = 0; i < workshops.Length; ++i) {
                    ImGui.TableNextColumn();
                    using var innerTable = ImRaii.Table($"table_{c}_{i}", 2, tableFlags);
                    if (innerTable) {
                        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed);
                        foreach (var rec in workshops[i].rec.Slots) {
                            ImGui.TableNextRow();

                            ImGui.TableNextColumn();
                            var iconSize = ImGui.GetTextLineHeight() * 1.5f;
                            var iconSizeVec = new Vector2(iconSize, iconSize);
                            var craftworkItemIcon = _craftSheet.GetRow(rec.CraftObjectId)!.Item.Value!.Icon;
                            ImGui.Image(Service.TextureProvider.GetFromGameIcon(new GameIconLookup(craftworkItemIcon)).GetWrapOrEmpty().Handle, iconSizeVec, Vector2.Zero, Vector2.One);

                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(_botNames.GetValueOrDefault(rec.CraftObjectId, $"#{rec.CraftObjectId}"));
                        }
                    }
                }
            }
        }
    }

    private void OverrideSideRecsLastWorkshopClipboard() {
        try {
            var overrideRecs = _parser.ParseRecOverrides(ImGui.GetClipboardText());
            if (overrideRecs.Count > Recommendations.Schedules.Count)
                throw new Exception($"Override list is longer than base schedule: {overrideRecs.Count} > {Recommendations.Schedules.Count}");
            OverrideSideRecsLastWorkshop(overrideRecs);
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}");
        }
    }

    private void OverrideSideRecsLastWorkshopSolver(bool nextWeek) {
        try {
            _favourReader.EnsureDemandFavoursAvailable(Service.TaskManager);
            Service.TaskManager.Enqueue(() => {
                try {
                    OverrideSideRecsLastWorkshop(_favourReader.SolveRecOverrides(nextWeek));
                }
                catch (Exception ex) {
                    ReportError($"Error: {ex.Message}");
                }
                return true;
            });
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}");
        }
    }

    private void OverrideSideRecsLastWorkshop(List<WorkshopSolver.WorkshopRec> overrides) {
        foreach ((var r, var o) in Recommendations.Schedules.Zip(overrides)) {
            if (r.Workshops.Count > 1)
                r.Workshops.RemoveAt(r.Workshops.Count - 1);
            r.Workshops.Add(o);
        }
        Recommendations = RecalculateUnlockedRecipes(Recommendations, _loadedNextWeek);
        if (overrides.Count > Recommendations.Schedules.Count)
            Service.ChatGui.Print("Warning: couldn't fit all overrides into base schedule", "visland");
    }

    private void OverrideSideRecsAsapClipboard() {
        try {
            var overrideRecs = _parser.ParseRecOverrides(ImGui.GetClipboardText());
            if (overrideRecs.Count > Recommendations.Schedules.Count * 4)
                throw new Exception($"Override list is longer than base schedule: {overrideRecs.Count} > 4 * {Recommendations.Schedules.Count}");
            OverrideSideRecsAsap(overrideRecs);
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}");
        }
    }

    private void OverrideSideRecsAsapSolver(bool nextWeek) {
        try {
            _favourReader.EnsureDemandFavoursAvailable(Service.TaskManager);
            Service.TaskManager.Enqueue(() => {
                try {
                    OverrideSideRecsAsap(_favourReader.SolveRecOverrides(nextWeek));
                }
                catch (Exception ex) {
                    ReportError($"Error: {ex.Message}");
                }
                return true;
            });
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}");
        }
    }

    private void OverrideSideRecsAsap(List<WorkshopSolver.WorkshopRec> overrides) {
        var nextOverride = 0;
        foreach (var r in Recommendations.Schedules) {
            var batchSize = Math.Min(4, overrides.Count - nextOverride);
            if (batchSize == 0)
                break;

            if (r.Workshops.Count > 1)
                r.Workshops.RemoveAt(r.Workshops.Count - 1);
            var maxLeft = 4 - batchSize;
            if (r.Workshops.Count > maxLeft)
                r.Workshops.RemoveRange(maxLeft, r.Workshops.Count - maxLeft);
            r.Workshops.AddRange(overrides.Skip(nextOverride).Take(batchSize));
            nextOverride += batchSize;
        }
        Recommendations = RecalculateUnlockedRecipes(Recommendations, _loadedNextWeek);
        if (nextOverride < overrides.Count)
            Service.ChatGui.Print("Warning: couldn't fit all overrides into base schedule", "visland");
    }

    private void ApplyRecommendations(bool nextWeek) {
        try {
            Recommendations = RecalculateUnlockedRecipes(Recommendations, nextWeek);
            _applier.ApplyRecommendations(Recommendations, nextWeek);
        }
        catch (Exception ex) {
            ReportError($"Error: {ex.Message}");
        }
    }

    private static WorkshopSolver.Recs RecalculateUnlockedRecipes(WorkshopSolver.Recs recommendations, bool nextWeek = false, bool notify = true)
        => WorkshopUtils.RecalculateRecipes(recommendations, nextWeek, notify);

    private static void ReportError(string msg, bool silent = false) {
        Service.Log.Error(msg);
        if (!silent)
            Service.ChatGui.PrintError(msg);
    }
}
