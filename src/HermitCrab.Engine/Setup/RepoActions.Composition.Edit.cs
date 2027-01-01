using HermitCrab.Engine.Catalog;
using HermitCrab.Engine.Folders;
using HermitCrab.Engine.Spec;
using HermitCrab.Engine.Toolchains;

namespace HermitCrab.Engine.Setup;

public sealed partial class RepoActions
{
    private ItemEditor BeginCompositionEdit(CatalogItem item)
    {
        var snapshot = new Dictionary<string, string?> { [RepoPath(SpecLoader.FileName)] = SourceYaml };
        try
        {
            var (owner, field) = new CompositionDraft(this).Existing(item.Id);
            if (field.Section is "fonts" or "dotfiles" || field.Section == "settings" && field.Check is null)
            {
                throw new InvalidOperationException(field.Section == "settings"
                    ? "Use the settings picker to change this library choice."
                    : "Edit the source asset directly. Removing the reference keeps the asset.");
            }

            var current = new ItemEdit
            {
                Id = item.Id,
                Note = field.Section is "manual" or "wishes" ? field.Value : field.Note ?? "",
                Stage = field.Stage,
                Recipe = field.Recipe,
                Check = field.Check ?? "",
                Path = field.Section == "folders" ? field.Value : "",
                Version = field.Section == "toolchains" ? field.Value : "",
                Via = Enum.TryParse<ToolchainInstaller>(field.Via, true, out var via) ? via : null,
                Default = field.Default is not null,
            };
            return new ItemEditor(this, item, current, snapshot)
            {
                CompositionOwner = (owner.Name, owner.Direct),
                Recipe = OfferedRecipe(field),
                HasOwnSetup = item.Item.SetupCheck is not null || item.Item.SetupLaunch is not null,
                HasStage = field.Section is "apps" or "cli",
                CanEditCheck = field.Section == "settings",
                Version = field.Section == "toolchains" ? EditVersion.Toolchain : EditVersion.None,
                Files = [SpecLoader.FileName],
            };
        }
        catch (Exception e) when (EditFailure(e))
        {
            return new ItemEditor(this, item, new ItemEdit(), snapshot) { Refusal = e.Message, OpenInstead = SpecLoader.FileName };
        }
    }

    private static void ApplyCompositionEdit(CompositionDraft draft, ItemEditor editor, ItemEdit edit)
    {
        var (owner, field) = draft.Existing(editor.Item.Id);
        if (editor.CompositionOwner != (owner.Name, owner.Direct))
        {
            throw new InvalidOperationException("The group changed. Reopen the item before editing.");
        }

        if (edit.Id != editor.Current.Id || edit.Profile is not null || edit.Os.Count > 0 || edit.NoneHere ||
            edit.Link.Length > 0 || edit.Installer is not null ||
            edit.Recipe != field.Recipe && edit.Recipe is not null && (field.Recipe is not null || edit.Recipe != editor.Recipe?.Ref) ||
            !editor.HasStage && edit.Stage is not null || edit.Stage is < 1 ||
            field.Section != "toolchains" && (edit.Version.Length != 0 || edit.Via is not null) ||
            field.Section is "folders" or "toolchains" && OptionalText(edit.Note) is not null)
        {
            throw new InvalidOperationException($"Cannot save these options for {field.Key}. Review the entry and try again.");
        }

        var after = field.Section switch
        {
            "apps" or "cli" => field with { Note = OptionalText(edit.Note), Stage = edit.Stage, Recipe = edit.Recipe },
            "manual" or "wishes" => field with { Value = edit.Note },
            "folders" when field.Id != WindowsFolders.Dropbox || WindowsFolders.EndsInDropbox(edit.Path.Trim()) =>
                field with { Value = edit.Path.Trim() },
            "settings" when field.Check is not null => field with { Note = OptionalText(edit.Note), Check = edit.Check },
            "toolchains" when edit.Via is { } via => ToolchainField(field.Id, via, edit.Version,
                edit.Default ? field.Default ?? edit.Version : null),
            _ => throw new InvalidOperationException($"Review the value of {field.Key} before saving."),
        };
        draft.Replace(owner, field, after);
    }

    private EditPlan PlanCompositionEdit(ItemEditor editor, ItemEdit edit)
    {
        try
        {
            var draft = new CompositionDraft(this);
            ApplyCompositionEdit(draft, editor, edit);
            if (draft.Editor.Yaml == SourceYaml)
            {
                return new EditPlan([], [], null) { Id = editor.Item.Id };
            }

            var review = draft.Editor.Review(SourceYaml);
            if (review.Errors.FirstOrDefault() is { } problem)
            {
                return EditPlan.Refused(problem);
            }

            var write = new EditWrite(SpecLoader.FileName, RepoPath(SpecLoader.FileName), SourceYaml, draft.Editor.Yaml);
            return new EditPlan([write], review.Changes.Count == 0 ? [$"Update {editor.Item.Id} in {SpecLoader.FileName}"] : review.Changes, null)
            {
                Id = editor.Item.Id,
                CompositionEdit = (editor, edit),
            };
        }
        catch (Exception e) when (EditFailure(e))
        {
            return EditPlan.Refused(e.Message);
        }
    }

    private Task<SetupResult> SaveCompositionEditAsync(ItemEditor editor, EditPlan plan, CancellationToken ct) =>
        ChangeCompositionAsync(draft =>
        {
            if (plan.CompositionEdit is not { } reviewed || reviewed.Editor != editor || plan.Id != editor.Item.Id ||
                plan.Writes is not [var write] || write.Before != SourceYaml || write.Path != RepoPath(SpecLoader.FileName))
            {
                throw new InvalidOperationException("Reopen the entry and review the change before saving.");
            }

            ApplyCompositionEdit(draft, editor, reviewed.Edit);
            if (draft.Editor.Yaml != write.After)
            {
                throw new InvalidOperationException("The reviewed change is out of date. Reopen the entry.");
            }
        }, ct);
}
