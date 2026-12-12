using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal sealed partial class RosterWindow
{
    private enum LineupEdit { None, Create, Copy, Rename, Delete }

    private const string LineupPopup = "管理阵容###StaticRosterLineup";
    private string lineupName = "";
    private LineupEdit lineupEdit;

    private RaidLineup DrawLineupPicker()
    {
        var addedDefault = config.EnsureLineups(owner);
        var lineups = config.RaidLineups[owner];
        var activeId = config.ActiveRaidLineups.GetValueOrDefault(owner);
        var active = lineups.FirstOrDefault(lineup => lineup.Id == activeId) ?? lineups[0];
        if (addedDefault || active.Id != activeId)
        {
            config.ActiveRaidLineups[owner] = active.Id;
            save();
        }

        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.53f);
        if (ImGui.BeginCombo("当前阵容", DisplayLineupName(active.Name)))
        {
            foreach (var lineup in lineups)
                if (ImGui.Selectable($"{DisplayLineupName(lineup.Name)}##{lineup.Id}", lineup.Id == active.Id) && lineup.Id != active.Id)
                    active = SelectLineup(lineup);
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if (ImGui.Button("管理阵容"))
            ImGui.OpenPopup("LineupActions");

        var openEditor = false;
        if (ImGui.BeginPopup("LineupActions"))
        {
            if (ImGui.MenuItem("新建空白阵容"))
                openEditor = StartLineupEdit(LineupEdit.Create, "");
            if (ImGui.MenuItem("复制当前阵容"))
                openEditor = StartLineupEdit(LineupEdit.Copy, $"{active.Name} 副本");
            if (ImGui.MenuItem("重命名"))
                openEditor = StartLineupEdit(LineupEdit.Rename, active.Name);
            if (lineups.Count > 1 && ImGui.MenuItem("删除当前阵容"))
                openEditor = StartLineupEdit(LineupEdit.Delete, active.Name);
            ImGui.EndPopup();
        }
        if (openEditor)
            ImGui.OpenPopup(LineupPopup);
        return DrawLineupEditor(lineups, active);
    }

    private bool StartLineupEdit(LineupEdit edit, string name)
    {
        lineupEdit = edit;
        lineupName = name;
        return true;
    }

    private RaidLineup DrawLineupEditor(List<RaidLineup> lineups, RaidLineup active)
    {
        ImGui.SetNextWindowSize(new Vector2(420, 0), ImGuiCond.Appearing);
        var open = true;
        if (!ImGui.BeginPopupModal(LineupPopup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
            return active;
        if (lineupEdit == LineupEdit.None)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return active;
        }

        if (lineupEdit == LineupEdit.Delete)
        {
            ImGui.TextWrapped($"删除「{active.Name}」的席位和临时替补安排？");
            if (ImGui.Button("删除阵容"))
            {
                lineups.Remove(active);
                active = SelectLineup(lineups[0]);
                ImGui.CloseCurrentPopup();
            }
        }
        else
        {
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 20);
            ImGui.InputTextWithHint("##LineupName", "例如 零式主队、绝本队", ref lineupName, 96);
            var name = lineupName.Trim();
            var duplicate = lineups.Any(lineup => (lineupEdit != LineupEdit.Rename || lineup.Id != active.Id) &&
                string.Equals(lineup.Name, name, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
                ImGui.TextColored(Warn, "已有同名阵容");
            ImGui.BeginDisabled(name.Length == 0 || duplicate);
            if (ImGui.Button("保存阵容"))
            {
                if (lineupEdit == LineupEdit.Rename)
                {
                    var index = lineups.IndexOf(active);
                    active = active with { Name = name };
                    lineups[index] = active;
                    save();
                }
                else
                {
                    var created = lineupEdit == LineupEdit.Copy ? active.Copy(name) : new RaidLineup(Guid.NewGuid(), name, [], []);
                    lineups.Add(created);
                    active = SelectLineup(created);
                }
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        if (ImGui.Button("取消"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        return active;
    }

    private RaidLineup SelectLineup(RaidLineup lineup)
    {
        config.ActiveRaidLineups[owner] = lineup.Id;
        selectedSeat = null;
        game.ClearPartyGear(owner);
        save();
        return lineup;
    }

    private static string DisplayLineupName(string name) => name.Replace("##", "＃＃", StringComparison.Ordinal);

    private bool DrawSubstitute(RaidLineup lineup, string slot, IReadOnlyList<RosterMember> members)
    {
        if (!lineup.Seats.TryGetValue(slot, out var original) || original.MemberId == 0)
            return false;

        var substitute = lineup.Substitutes.GetValueOrDefault(slot);
        var official = members.FirstOrDefault(member => member.ContentId == original.MemberId);
        var current = members.FirstOrDefault(member => member.ContentId == substitute?.MemberId);
        var choices = members.Where(member => member.ContentId != original.MemberId && lineup.CanAssign(slot, member.ContentId))
            .OrderByDescending(member => DetailsFor(member.ContentId).Tags?.Contains("替补") == true).ToArray();
        var changed = false;
        if (substitute is not null && official is not null)
            ImGui.TextDisabled($"正式队员 · {official.Name}");
        ImGui.BeginDisabled(choices.Length == 0);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.50f);
        if (ImGui.BeginCombo("临时替补", current is null ? "选择替补" : MemberDisplay(current, DetailsFor(current.ContentId))))
        {
            foreach (var member in choices)
                if (ImGui.Selectable($"{MemberDisplay(member, DetailsFor(member.ContentId))} · {gear.WorldName(member.HomeWorld)}##{member.ContentId}",
                    member.ContentId == substitute?.MemberId))
                    changed = lineup.TrySubstitute(slot, member.ContentId);
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        if (choices.Length == 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("可以从成员名单里添加候补，或选一位未分配席位的队员。");
        if (substitute is not null)
        {
            ImGui.SameLine();
            if (ImGui.Button("恢复正式队员"))
                changed = lineup.Substitutes.Remove(slot);
        }
        if (changed)
        {
            game.ClearPartyGear(owner);
            save();
        }
        return changed;
    }
}
