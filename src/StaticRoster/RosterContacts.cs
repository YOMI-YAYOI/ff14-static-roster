using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace StaticRoster;

internal sealed partial class RosterWindow
{
    private const string InviteWaiting = "等待回应";
    private const string MemberDetailsPopup = "编辑队员###StaticRosterMemberDetails";
    private static readonly RosterMemberDetails EmptyMemberDetails = new();
    private string rosterSearch = "";
    private bool onlyInvitable;
    private ulong editingMember;
    private bool openMemberDetails;
    private string editNickname = "";
    private string editTags = "";
    private string editNote = "";
    private bool editPinned;

    private sealed record RosterRow(RosterMember Member, RosterMemberDetails Details, Presence Presence, string? InviteBlock);

    private RosterMemberDetails DetailsFor(ulong id) =>
        config.MemberDetails.GetValueOrDefault(owner)?.GetValueOrDefault(id) ?? EmptyMemberDetails;

    private void UpdateDetails(ulong id, RosterMemberDetails details)
    {
        if (!config.MemberDetails.TryGetValue(owner, out var saved))
            config.MemberDetails[owner] = saved = [];
        if (details.Nickname.Length == 0 && details.Tags is not { Length: > 0 } && details.Note.Length == 0 && !details.Pinned)
            saved.Remove(id);
        else
            saved[id] = details;
        save();
    }

    private static string MemberDisplay(RosterMember member, RosterMemberDetails details) =>
        details.Nickname.Length == 0 ? member.Name : details.Nickname.Replace("##", "＃＃", StringComparison.Ordinal);

    private string MemberCaption(RosterMember member, RosterMemberDetails details)
    {
        var location = gear.WorldName(member.HomeWorld);
        var label = details.Nickname.Length == 0 ? location : $"{member.Name} · {location}";
        return details.Tags is { Length: > 0 } tags ? $"{label} · {string.Join("、", tags)}" : label;
    }

    private void DrawRosterFilters(GameView view)
    {
        ImGui.Checkbox("只看可邀请", ref onlyInvitable);
        if (onlyInvitable && view.InviteBlock is { } issue && ImGui.IsItemHovered())
            ImGui.SetTooltip(issue);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##SearchRoster", "搜索昵称、角色名或标签", ref rosterSearch, 128);
    }

    private RosterRow[] GetRosterRows(GameView view, IReadOnlyList<RosterMember> members)
    {
        var now = DateTimeOffset.UtcNow;
        var query = rosterSearch.Trim();
        return members.Select(member =>
        {
            var (presence, contact) = GameRoster.Lookup(view, member.ContentId);
            var block = GameRoster.InvitationBlock(view, member.ContentId, presence, contact);
            if (block is null && inviteCooldowns.GetValueOrDefault(member.ContentId) > now)
                block = InviteWaiting;
            return new RosterRow(member, DetailsFor(member.ContentId), presence, block);
        }).Where(row => (!onlyInvitable || row.InviteBlock is null) &&
            (query.Length == 0 || row.Member.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Details.Nickname.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             row.Details.Tags?.Any(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase)) == true))
            .OrderByDescending(row => row.Member.ContentId == owner)
            .ThenByDescending(row => row.Details.Pinned)
            .ToArray();
    }

    private void DrawMemberActions(GameView view, RosterMember member, RosterMemberDetails details)
    {
        var showNote = details.Note.Length != 0 && ImGui.IsItemHovered();
        if (!ImGui.BeginPopupContextItem("RosterMemberActions"))
        {
            if (showNote)
            {
                ImGui.BeginTooltip();
                ImGui.PushTextWrapPos(ImGui.GetFontSize() * 24);
                ImGui.TextUnformatted(details.Note);
                ImGui.PopTextWrapPos();
                ImGui.EndTooltip();
            }
            return;
        }
        if (ImGui.MenuItem("编辑队员"))
            EditMemberDetails(member);
        if (ImGui.MenuItem(details.Pinned ? "取消置顶" : "置顶"))
            UpdateDetails(member.ContentId, details with { Pinned = !details.Pinned });
        if (ImGui.MenuItem("打开密语频道"))
            game.PrepareTell(view.Owner, member, gear.WorldName(member.HomeWorld));
        ImGui.EndPopup();
    }

    private void EditMemberDetails(RosterMember member)
    {
        editingMember = member.ContentId;
        var details = DetailsFor(editingMember);
        editNickname = details.Nickname;
        editTags = string.Join("、", details.Tags ?? []);
        editNote = details.Note;
        editPinned = details.Pinned;
        openMemberDetails = true;
    }

    private void DrawMemberDetailsEditor(IReadOnlyList<RosterMember> members)
    {
        if (openMemberDetails)
        {
            openMemberDetails = false;
            ImGui.OpenPopup(MemberDetailsPopup);
        }
        ImGui.SetNextWindowSize(new Vector2(470, 280), ImGuiCond.Appearing);
        var opened = true;
        if (!ImGui.BeginPopupModal(MemberDetailsPopup, ref opened))
            return;
        var member = members.FirstOrDefault(entry => entry.ContentId == editingMember);
        if (member is null)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.TextColored(Gold, member.Name);
        ImGui.InputTextWithHint("昵称", "显示在固定队名单", ref editNickname, 76);
        ImGui.InputTextWithHint("标签", "例如 主力、替补、可切奶", ref editTags, 180);
        ImGui.Checkbox("置顶队员", ref editPinned);
        ImGui.InputTextMultiline("备注", ref editNote, 600, new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 4));
        if (ImGui.Button("保存"))
        {
            UpdateDetails(member.ContentId, new(editNickname.Trim(), ParseContactTags(editTags), editNote.Trim(), editPinned));
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("取消"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    internal static string[] ParseContactTags(string text) =>
        text.Split(['、', ',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}
