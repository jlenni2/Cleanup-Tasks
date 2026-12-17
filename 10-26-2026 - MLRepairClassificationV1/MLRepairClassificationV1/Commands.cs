using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Geometry;

namespace MLRepairClassificationV1;

public sealed class Commands
{
    [CommandMethod("MLREPAIRCLASSIFY", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void ClassifySelection()
    {
        Document? document = Application.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }

        Editor editor = document.Editor;
        Database database = document.Database;

        PromptSelectionResult selection = GetSelection(editor);
        if (selection.Status != PromptStatus.OK || selection.Value.Count == 0)
        {
            editor.WriteMessage("\nMLRepair Classification V1: Nothing selected.");
            return;
        }

        AnalysisResult result;
        using (Transaction transaction = database.TransactionManager.StartTransaction())
        {
            var classifier = new Classifier(transaction);
            result = classifier.Analyze(selection.Value.GetObjectIds());
            WriteReport(editor, result);
            ShowTransientDiagnostics(editor, transaction, result);
            transaction.Commit();
        }
    }

    private static PromptSelectionResult GetSelection(Editor editor)
    {
        PromptSelectionResult implied = editor.SelectImplied();
        if (implied.Status == PromptStatus.OK && implied.Value.Count > 0)
        {
            editor.SetImpliedSelection(Array.Empty<ObjectId>());
            return implied;
        }

        var options = new PromptSelectionOptions
        {
            MessageForAdding = "\nSelect components for one intended MLeader: ",
            MessageForRemoval = "\nRemove components: ",
            AllowDuplicates = false
        };
        return editor.GetSelection(options);
    }

    private static void WriteReport(Editor editor, AnalysisResult result)
    {
        editor.WriteMessage("\n\n=== MLRepair Classification V1 ===");
        editor.WriteMessage($"\nSelected objects: {result.Entities.Count}");
        editor.WriteMessage($"\nReference text height: {result.ReferenceTextHeight:0.####}");
        editor.WriteMessage($"\nConnection tolerance: {result.ConnectionTolerance:0.####}");

        int index = 1;
        foreach (EntityInfo info in result.Entities
                     .OrderBy(e => DisplayOrder(e.Kind))
                     .ThenBy(e => e.Handle, StringComparer.OrdinalIgnoreCase))
        {
            editor.WriteMessage(
                $"\n[{index:00}] {info.Kind,-18} " +
                $"Handle={info.Handle,-8} Type={info.DxfName,-12} " +
                $"Score={info.Confidence:0.00}");
            editor.WriteMessage($"\n     {info.Reason}");
            editor.WriteMessage(
                $"\n     Layer={info.Layer}; Color={info.ColorDescription}");
            index++;
        }

        editor.WriteMessage("\n--- Association Summary ---");
        editor.WriteMessage($"\nText: {(result.HasText ? "FOUND" : "MISSING")}");
        editor.WriteMessage($"\nLeader geometry: {(result.HasLeader ? "FOUND" : "MISSING")}");
        editor.WriteMessage($"\nArrowhead: {(result.HasArrow ? "FOUND" : "MISSING")}");
        editor.WriteMessage($"\nAssociation confidence: {result.AssociationConfidence:0.00}");
        editor.WriteMessage($"\nPotential reconstruction tier: {result.ReconstructionTier}");
        editor.WriteMessage($"\nMajority layer: {result.LayerVote}");
        editor.WriteMessage($"\nMajority color: {result.ColorVote}");

        if ((!result.HasText || !result.HasLeader || !result.HasArrow) && result.HasBlock)
        {
            editor.WriteMessage(
                "\nWARNING: Insufficient core components were detected and one or more " +
                "ordinary block references were ignored. If a required arrowhead, text " +
                "frame, or leader component is inside a block, explode that block and retry.");
        }

        if ((!result.HasText || !result.HasLeader || !result.HasArrow) && result.HasXref)
        {
            editor.WriteMessage(
                "\nNOTE: Xref references were ignored. Xrefs should not be exploded for this command.");
        }

        editor.WriteMessage("\nNo drawing objects were modified.");
    }

    private static int DisplayOrder(ComponentKind kind) => kind switch
    {
        ComponentKind.Text => 0,
        ComponentKind.Arrowhead => 1,
        ComponentKind.LeaderShaft => 2,
        ComponentKind.Landing => 3,
        ComponentKind.TextFrame => 4,
        ComponentKind.ExistingMLeader => 5,
        _ => 6
    };

    private static void ShowTransientDiagnostics(
        Editor editor,
        Transaction transaction,
        AnalysisResult result)
    {
        var manager = TransientManager.CurrentTransientManager;
        var viewports = new IntegerCollection();
        var clones = new List<Entity>();

        try
        {
            foreach (EntityInfo info in result.Entities.Where(e =>
                         e.Kind is not ComponentKind.IgnoredBlock and
                         not ComponentKind.IgnoredXref))
            {
                if (transaction.GetObject(info.Id, OpenMode.ForRead, false) is not Entity source)
                {
                    continue;
                }

                if (source.Clone() is not Entity clone)
                {
                    continue;
                }

                clone.Color = DiagnosticColors.Color(info.Kind);
                manager.AddTransient(
                    clone,
                    TransientDrawingMode.DirectShortTerm,
                    128,
                    viewports);
                clones.Add(clone);
            }

            editor.Regen();
            var prompt = new PromptStringOptions(
                "\nDiagnostic colors: red=arrow, blue=leader, green=landing, " +
                "yellow=text, magenta=frame, cyan=MLeader, gray=ignored. " +
                "Press Enter to clear: ")
            {
                AllowSpaces = true,
                DefaultValue = string.Empty,
                UseDefaultValue = true
            };
            editor.GetString(prompt);
        }
        finally
        {
            foreach (Entity clone in clones)
            {
                try
                {
                    manager.EraseTransient(clone, viewports);
                }
                catch
                {
                    // Continue cleaning up the remaining diagnostic clones.
                }
                clone.Dispose();
            }
            editor.Regen();
        }
    }
}
