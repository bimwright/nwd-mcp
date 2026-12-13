using System.Text;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Owner decision Q9 9.3: nwd_save_skill / nwd_delete_skill and their store (rvt-mcp UserSkillStore parity), in a
/// temporary folder only. Shell cases call the real server methods; the skills never reach Navisworks.
/// </summary>
public sealed class UserSkillToolTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-user-skills-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private UserSkillStore Store() => new(_dir);

    private string SkillFile(string name) => Path.Combine(_dir, name, "SKILL.md");

    // Q9 9.3 shell case: save writes SKILL.md in local storage only; nothing is sent to Navisworks.
    [Fact]
    public void Q9_save_skill_writes_a_canonical_skill_file_without_the_plugin()
    {
        using var plugin = new FakePlugin();
        var meta = new MetaTools(plugin.Client);

        var saved = JObject.Parse(meta.SaveSkill("clash-review-checklist", "Team clash review steps.", "# Clash review\r\n1. List the sets.", false));

        Assert.True((bool?)saved["ok"]);
        Assert.Equal("created", (string?)saved["action"]);
        Assert.Equal("skill://clash-review-checklist/SKILL.md", (string?)saved["skill"]);
        var file = Path.Combine(plugin.Config.SkillDirectory, "clash-review-checklist", "SKILL.md");
        Assert.Equal(file, (string?)saved["path"]);
        Assert.Equal("---\nname: clash-review-checklist\ndescription: \"Team clash review steps.\"\n---\n\n# Clash review\n1. List the sets.\n",
            File.ReadAllText(file, Encoding.UTF8));
        Assert.Equal(Encoding.UTF8.GetByteCount(File.ReadAllText(file)), (int?)saved["bytes"]);
        Assert.Empty(plugin.Received);

        var conflict = JObject.Parse(meta.SaveSkill("clash-review-checklist", "Other.", "# Other", false));
        Assert.Equal("CONFLICT", (string?)conflict["error"]?["code"]);
        var updated = JObject.Parse(meta.SaveSkill("clash-review-checklist", "Other.", "# Other", true));
        Assert.Equal("updated", (string?)updated["action"]);
        Assert.Contains("# Other", File.ReadAllText(file));
    }

    // Q9 9.3 shell case: delete removes the user skill and its folder; a missing one is NOT_FOUND.
    [Fact]
    public void Q9_delete_skill_removes_the_user_skill_without_the_plugin()
    {
        using var plugin = new FakePlugin();
        var meta = new MetaTools(plugin.Client);
        meta.SaveSkill("clash-review-checklist", "Team clash review steps.", "# Clash review", false);

        var deleted = JObject.Parse(meta.DeleteSkill("skill://clash-review-checklist/SKILL.md"));

        Assert.True((bool?)deleted["deleted"]);
        Assert.Equal("clash-review-checklist", (string?)deleted["name"]);
        Assert.False(Directory.Exists(Path.Combine(plugin.Config.SkillDirectory, "clash-review-checklist")));
        Assert.Equal("NOT_FOUND", (string?)JObject.Parse(meta.DeleteSkill("clash-review-checklist"))["error"]?["code"]);
        Assert.Empty(plugin.Received);
    }

    // BW-PERM-001: hidden under --read-only; a direct call is refused too and writes nothing.
    [Fact]
    public void Q9_skill_changes_are_refused_under_read_only()
    {
        using var plugin = new FakePlugin(readOnly: true);
        var meta = new MetaTools(plugin.Client);

        Assert.Equal("READ_ONLY", (string?)JObject.Parse(meta.SaveSkill("my-skill", "Desc.", "# Body", false))["error"]?["code"]);
        Assert.Equal("READ_ONLY", (string?)JObject.Parse(meta.DeleteSkill("my-skill"))["error"]?["code"]);
        Assert.False(Directory.Exists(plugin.Config.SkillDirectory));
    }

    // Q9 9.3: a bundled skill can be neither overwritten nor deleted, under any spelling.
    [Theory]
    [InlineData("nwd-review")]
    [InlineData("nwd_review")]
    [InlineData("NWD-REVIEW")]
    [InlineData("skill://nwd-review/SKILL.md")]
    public void Q9_bundled_skills_cannot_be_overwritten_or_deleted(string name)
    {
        var (saved, _, saveError) = Store().Save(name, "Replace.", "# Body", overwrite: true);
        var (deleted, deleteError) = Store().Delete(name);

        Assert.Null(saved);
        Assert.Null(deleted);
        Assert.Contains("bundled", saveError);
        Assert.Contains("bundled", deleteError);
        Assert.False(Directory.Exists(_dir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("My-Skill")]
    [InlineData("-skill")]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("con")]
    [InlineData("bad\u0001name")]
    public void Q9_invalid_skill_names_are_refused(string name)
    {
        var (saved, _, error) = Store().Save(name, "Desc.", "# Body", overwrite: false);

        Assert.Null(saved);
        Assert.StartsWith("INVALID_ARGUMENT", error);
        Assert.False(Directory.Exists(_dir));
    }

    // Q9 9.3: the rvt-mcp limits (96 KiB file, 500-character description, 50 skills).
    [Fact]
    public void Q9_size_description_and_count_limits_are_enforced()
    {
        Assert.Contains("byte limit", Store().Save("big", "Desc.", "# Big\n" + new string('x', UserSkillStore.MaxSkillFileBytes), false).Error);
        Assert.Contains("500", Store().Save("long", new string('d', UserSkillStore.MaxDescriptionLength + 1), "# Body", false).Error);
        Assert.Contains("required", Store().Save("empty", "Desc.", "   ", false).Error);

        for (var i = 0; i < UserSkillStore.MaxUserSkills; i++)
            Assert.Null(Store().Save("skill-" + i, "Desc.", "# Body", false).Error);
        var (saved, _, error) = Store().Save("one-more", "Desc.", "# Body", false);
        Assert.Null(saved);
        Assert.StartsWith("LIMIT_EXCEEDED", error);
        Assert.Null(Store().Save("skill-0", "Replaced.", "# Body", true).Error);
        Assert.Equal(UserSkillStore.MaxUserSkills, Store().ListAll().Count);
    }

    // rvt-mcp parity: pasted SKILL.md frontmatter is replaced by the canonical one; a different name is refused.
    [Fact]
    public void Q9_pasted_frontmatter_is_stripped_and_a_mismatched_name_or_required_toolsets_is_refused()
    {
        var (saved, _, error) = Store().Save("my-skill", "Desc.", "---\nname: my-skill\ndescription: Old\n---\n\n# Body", false);
        Assert.Null(error);
        Assert.Equal("# Body", saved!.Body);

        Assert.Contains("does not match", Store().Save("my-skill", "Desc.", "---\nname: other\n---\n# Body", true).Error);
        Assert.Contains("required_toolsets", Store().Save("my-skill", "Desc.", "---\nname: my-skill\nrequired_toolsets: [query]\n---\n# Body", true).Error);
    }

    // R4-03#1: required_toolsets-only pasted frontmatter is refused without writing anything; on-disk SKILL.md
    // declaring required_toolsets is not served; plain Markdown horizontal rules are preserved unchanged.
    [Fact]
    public void Q9_required_toolsets_only_frontmatter_is_refused_and_plain_horizontal_rule_is_preserved()
    {
        using var plugin = new FakePlugin();
        var meta = new MetaTools(plugin.Client);

        foreach (var pasted in new[] { "---\nrequired_toolsets: query\n---\n# Body", "---\nrequired_toolsets:\n  - query\n---\n# Body" })
        {
            var (saved, _, error) = Store().Save("rt-only", "Desc.", pasted, false);
            Assert.Null(saved);
            Assert.StartsWith("INVALID_ARGUMENT:", error);
            Assert.Contains("required_toolsets", error);
            Assert.False(File.Exists(SkillFile("rt-only")));

            var toolReply = JObject.Parse(meta.SaveSkill("rt-only", "Desc.", pasted, false));
            Assert.False((bool?)toolReply["ok"]);
            Assert.Equal("INVALID_ARGUMENT", (string?)toolReply["error"]?["code"]);
            Assert.False(Directory.Exists(plugin.Config.SkillDirectory));
        }

        // Manually placed SKILL.md with required_toolsets in frontmatter is skipped by ListAll / TryFindByUri.
        Store().Save("valid-skill", "Valid.", "# Valid body", false);
        var manualDir = Path.Combine(_dir, "manual-rt");
        Directory.CreateDirectory(manualDir);
        File.WriteAllText(Path.Combine(manualDir, "SKILL.md"),
            "---\nname: manual-rt\ndescription: \"Manual skill.\"\nrequired_toolsets: query\n---\n\n# Body\n");
        var listed = Store().ListAll();
        Assert.Single(listed);
        Assert.Equal("valid-skill", listed[0].Name);
        Assert.False(Store().TryFindByUri("skill://manual-rt/SKILL.md", out _));

        // Plain Markdown horizontal rule at the start of content is accepted unchanged.
        var (hrSingle, _, hrSingleError) = Store().Save("hr-single", "Desc.", "---\n\n# Heading", false);
        Assert.Null(hrSingleError);
        Assert.Equal("---\n\n# Heading", hrSingle!.Body);

        var (hrPair, _, hrPairError) = Store().Save("hr-pair", "Desc.", "---\n\n# First\n\n---\n\n# Second", false);
        Assert.Null(hrPairError);
        Assert.Equal("---\n\n# First\n\n---\n\n# Second", hrPair!.Body);
    }

    // Q9 9.3: the served text starts with a notice that the skill is user-saved, not bimwright guidance.
    [Fact]
    public void Q9_served_user_skill_is_marked_and_listed_after_validation()
    {
        Store().Save("my-skill", "Desc.", "# Body", false);
        Directory.CreateDirectory(Path.Combine(_dir, "broken"));
        File.WriteAllText(Path.Combine(_dir, "broken", "SKILL.md"), "no frontmatter");

        var record = Assert.Single(Store().ListAll());
        Assert.True(Store().TryFindByUri("skill://my-skill/SKILL.md", out var found));
        Assert.False(Store().TryFindByUri("skill://broken/SKILL.md", out _));
        Assert.False(Store().TryFindByUri("skill://nwd-review/SKILL.md", out _));
        Assert.Equal(record.Sha256, found.Sha256);
        var served = UserSkillStore.BuildServedMarkdown(record);
        Assert.StartsWith("---\nname: my-skill\ndescription: \"Desc.\"\n---\n\n" + UserSkillStore.ServedNotice + "\n\n# Body\n", served);
        Assert.Equal(record.SkillUri, UserSkillStore.BuildPackage(record).Skill.ProtocolSkill!.Uri);
    }

    // rvt-mcp parity: a linked skill folder or skills root is never followed, read, written or deleted through.
    [Fact]
    public void Q9_a_linked_skill_folder_or_root_is_refused()
    {
        var target = Path.Combine(_dir, "external");
        Directory.CreateDirectory(target);
        var decoy = Path.Combine(target, "SKILL.md");
        File.WriteAllText(decoy, "---\nname: linked\ndescription: \"Decoy.\"\n---\n\n# Decoy\n");
        var root = Path.Combine(_dir, "skills");
        Directory.CreateDirectory(root);
        var linkedSkill = Path.Combine(root, "linked");
        var linkedRoot = Path.Combine(_dir, "linked-root");
        Directory.CreateSymbolicLink(linkedSkill, target);
        Directory.CreateSymbolicLink(linkedRoot, root);
        try
        {
            var store = new UserSkillStore(root);
            Assert.Empty(store.ListAll());
            Assert.False(store.TryFindByUri("skill://linked/SKILL.md", out _));
            Assert.Contains("reparse point", store.Save("linked", "Overwrite.", "# Body", true).Error);
            Assert.Contains("reparse point", store.Delete("linked").Error);
            Assert.Contains("Decoy", File.ReadAllText(decoy));

            var viaRoot = new UserSkillStore(linkedRoot);
            Assert.Contains("reparse point", viaRoot.Save("fresh", "Desc.", "# Body", false).Error);
            Assert.False(File.Exists(Path.Combine(root, "fresh", "SKILL.md")));
        }
        finally
        {
            Directory.Delete(linkedSkill);
            Directory.Delete(linkedRoot);
        }
    }
}
