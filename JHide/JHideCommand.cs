// JHIDE: hide cluttered topo objects by moving them to a frozen "<layer>-HIDE" copy of their layer.
//
// Command line flow:
//   JHIDE [Hide/Unhide/Count/Types] <Hide>
//     Hide   - select objects; each goes to "<its layer>-HIDE" (created as a copy if needed), which is frozen.
//     Unhide - [All/Layer/Pick]: put hidden objects back on their original layer.
//     Count  - report what JHIDE has hidden, per -HIDE layer and per object type.
//     Types  - toggle which object types Hide will pick up (Points, Text, Linework, Leaders).
//
// Every object JHIDE moves gets XData recording its original layer, so Unhide and Count
// can find exactly what this command changed (and not things someone put on a -HIDE layer by hand).

using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
// EDU: Civil 3D has its own class named "Entity", which clashes with AutoCAD's Entity.
// A namespace alias ("CivilDb") lets us name Civil types explicitly (CivilDb.CogoPoint)
// without importing the whole Civil namespace and making "Entity" ambiguous.
using CivilDb = Autodesk.Civil.DatabaseServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

// EDU: This assembly attribute tells AutoCAD which class holds the commands, so it
// doesn't have to scan every type in the DLL at NETLOAD. Optional, but faster and explicit.
[assembly: CommandClass(typeof(JHide.JHideCommand))]

namespace JHide
{
    // EDU: [Flags] marks an enum whose values are bits that combine (Points | Text = 3).
    // Each value is a power of 2 so every type gets its own bit; "&" tests a bit, "|" sets one, "^" toggles one.
    [Flags]
    public enum HideTypes
    {
        None = 0,
        Points = 1,
        Text = 2,
        Linework = 4,
        Leaders = 8,
        All = Points | Text | Linework | Leaders
    }

    // EDU: A "record" is a compact class for plain data. The compiler writes the constructor,
    // properties and equality for you. Used here to carry one hidden object's info around.
    internal record HiddenItem(ObjectId Id, ObjectId LayerId, string LayerName, HideTypes? Type);

    public class JHideCommand
    {
        private const string Suffix = "-HIDE";
        private const string AppName = "JHIDE"; // registered application name for our XData

        // EDU: "static" means one shared value for the whole AutoCAD session, not one per command run.
        // So your Types choice is remembered between JHIDE runs until AutoCAD closes.
        private static HideTypes _types = HideTypes.Points;

        [CommandMethod("JHIDE")]
        public void JHide()
        {
            Document doc = AcApp.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;

            // EDU: An exception that escapes a command can take AutoCAD down with it.
            // Catching AutoCAD's own exception type here turns failures into a message instead.
            try
            {
                while (true)
                {
                    var pko = new PromptKeywordOptions($"\nJHIDE (types: {Describe(_types)})");
                    pko.Keywords.Add("Hide");
                    pko.Keywords.Add("Unhide");
                    pko.Keywords.Add("Count");
                    pko.Keywords.Add("Types");
                    pko.Keywords.Default = "Hide";
                    pko.AllowNone = true;               // Enter accepts the default
                    pko.AppendKeywordsToMessage = true; // AutoCAD adds " [Hide/Unhide/Count/Types] <Hide>:"

                    PromptResult pr = ed.GetKeywords(pko);
                    if (pr.Status == PromptStatus.Cancel || pr.Status == PromptStatus.Error) return;
                    string choice = pr.Status == PromptStatus.None ? "Hide" : pr.StringResult;

                    switch (choice)
                    {
                        case "Types":
                            PromptTypes(ed);
                            continue; // back to the main prompt
                        case "Hide":
                            RunHide(doc);
                            return;
                        case "Unhide":
                            RunUnhide(doc);
                            return;
                        case "Count":
                            RunCount(doc);
                            return;
                    }
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                ed.WriteMessage($"\nJHIDE failed: {ex.ErrorStatus} - {ex.Message}");
            }
            // EDU: catch blocks are tried top to bottom, so the specific AutoCAD type goes first and
            // System.Exception (the base of every .NET exception) catches anything else, e.g. a bad cast.
            catch (System.Exception ex)
            {
                ed.WriteMessage($"\nJHIDE failed: {ex.GetType().Name} - {ex.Message}");
            }
        }

        // ---------------------------------------------------------------- Types

        private static void PromptTypes(Editor ed)
        {
            while (true)
            {
                var pko = new PromptKeywordOptions($"\nHide types are now: {Describe(_types)}. Toggle");
                pko.Keywords.Add("Points");
                pko.Keywords.Add("Text");
                pko.Keywords.Add("Linework");
                // EDU: The capital letters in a keyword are its shortcut. "Linework" and "Leaders"
                // both start with L, so Leaders gets the local name "LEaders": type L for Linework, LE for Leaders.
                pko.Keywords.Add("Leaders", "LEaders", "LEaders");
                pko.Keywords.Add("All");
                pko.Keywords.Add("Done");
                pko.Keywords.Default = "Done";
                pko.AllowNone = true;
                pko.AppendKeywordsToMessage = true;

                PromptResult pr = ed.GetKeywords(pko);
                if (pr.Status != PromptStatus.OK || pr.StringResult == "Done") return;

                _types = pr.StringResult switch
                {
                    "Points" => _types ^ HideTypes.Points,
                    "Text" => _types ^ HideTypes.Text,
                    "Linework" => _types ^ HideTypes.Linework,
                    "Leaders" => _types ^ HideTypes.Leaders,
                    "All" => HideTypes.All,
                    _ => _types
                };
            }
        }

        // ---------------------------------------------------------------- Hide

        private static void RunHide(Document doc)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;

            if (_types == HideTypes.None)
            {
                ed.WriteMessage("\nNo object types are on. Use the Types option first.");
                return;
            }

            var pso = new PromptSelectionOptions
            {
                MessageForAdding = $"\nSelect objects to hide ({Describe(_types)}): "
            };
            // EDU: A SelectionFilter makes AutoCAD ignore other object types while the user is selecting,
            // so a big crossing window only grabs what we can actually hide.
            PromptSelectionResult psr = ed.GetSelection(pso, BuildTypeFilter(_types));
            if (psr.Status != PromptStatus.OK) return;

            int hidden = 0, skippedLocked = 0, skippedAlready = 0, skippedType = 0;
            var currentLayerWarnings = new List<string>();

            // EDU: A Transaction groups database edits: nothing is saved until Commit(), and if an
            // exception skips Commit(), "using" disposes the transaction and every change in it is rolled back.
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                EnsureRegApp(db, tr);
                var layerTable = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                // EDU: A Dictionary caches "source layer -> its -HIDE layer" so we look each one up once,
                // not once per object. Matters when you hide 500 points from the same layer.
                var hideLayerFor = new Dictionary<ObjectId, ObjectId>();

                foreach (ObjectId id in psr.Value.GetObjectIds())
                {
                    var ent = (Entity)tr.GetObject(id, OpenMode.ForRead);

                    // Second check after the selection filter: the DXF name POLYLINE also covers
                    // polyface meshes, which aren't linework. Categorize() looks at the real .NET type.
                    // EDU: "is not HideTypes cat" is a pattern match: it tests for null and, if not null,
                    // puts the value in a new variable "cat" in one step.
                    if (Categorize(ent) is not HideTypes cat || (cat & _types) == 0) { skippedType++; continue; }

                    var srcLayer = (LayerTableRecord)tr.GetObject(ent.LayerId, OpenMode.ForRead);
                    if (srcLayer.IsLocked) { skippedLocked++; continue; }
                    if (srcLayer.Name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) { skippedAlready++; continue; }

                    if (!hideLayerFor.TryGetValue(srcLayer.ObjectId, out ObjectId hideLayerId))
                    {
                        hideLayerId = GetOrCreateHideLayer(tr, layerTable, srcLayer);
                        hideLayerFor[srcLayer.ObjectId] = hideLayerId;
                    }

                    // EDU: Objects are opened read-only first (cheaper, and no undo record) and only
                    // upgraded to write once we know we'll change them.
                    ent.UpgradeOpen();
                    ent.LayerId = hideLayerId;

                    // EDU: XData is extra data attached to an object, grouped under a registered app name.
                    // Assigning XData only replaces the data for the app names in the buffer (here JHIDE),
                    // so XData other programs put on the object is left alone.
                    ent.XData = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, srcLayer.Name));
                    hidden++;
                }

                // Freeze every -HIDE layer we used, including existing ones someone had thawed.
                foreach (ObjectId hideLayerId in hideLayerFor.Values.Distinct())
                {
                    var ltr = (LayerTableRecord)tr.GetObject(hideLayerId, OpenMode.ForWrite);
                    // The current layer can't be frozen; AutoCAD would throw.
                    if (hideLayerId == db.Clayer) { currentLayerWarnings.Add(ltr.Name); continue; }
                    ltr.IsFrozen = true;
                }

                tr.Commit();
            }

            // EDU: Freezing a layer through the API doesn't always redraw the screen by itself; Regen forces it.
            ed.Regen();

            ed.WriteMessage($"\nJHIDE: hid {hidden} object(s).");
            if (skippedAlready > 0) ed.WriteMessage($"\n  {skippedAlready} already on a {Suffix} layer, left as is.");
            if (skippedLocked > 0) ed.WriteMessage($"\n  {skippedLocked} on locked layers, skipped.");
            if (skippedType > 0) ed.WriteMessage($"\n  {skippedType} not a selected type, skipped.");
            foreach (string name in currentLayerWarnings)
                ed.WriteMessage($"\n  Layer {name} is the current layer, so it was not frozen. Change layers and freeze it manually.");
        }

        private static ObjectId GetOrCreateHideLayer(Transaction tr, LayerTable layerTable, LayerTableRecord src)
        {
            string hideName = src.Name + Suffix;
            if (layerTable.Has(hideName)) return layerTable[hideName]; // reuse; don't overwrite its properties

            // Throws if the name is invalid (e.g. over 255 characters).
            SymbolUtilityServices.ValidateSymbolName(hideName, false);

            // EDU: Only the name is set before the layer joins the drawing. Some layer properties
            // (transparency, description) are stored as XData, and XData needs a database, so setting
            // them on a layer that isn't in the drawing yet throws eNoDatabase. Copying everything
            // after Add() avoids that whole class of error.
            var hide = new LayerTableRecord { Name = hideName };

            // EDU: GetObject opened the table read-only. Calling UpgradeOpen on something already open
            // for write throws, so check IsWriteEnabled first.
            if (!layerTable.IsWriteEnabled) layerTable.UpgradeOpen();
            ObjectId newId = layerTable.Add(hide);
            // EDU: New objects must be registered with the transaction, or they aren't committed/undone with it.
            tr.AddNewlyCreatedDBObject(hide, true);

            // Now that the layer is in the drawing, copy the source layer's properties.
            hide.Color = src.Color;
            hide.LinetypeObjectId = src.LinetypeObjectId;
            hide.LineWeight = src.LineWeight;
            hide.Transparency = src.Transparency;
            hide.IsPlottable = src.IsPlottable;
            hide.Description = src.Description;
            try
            {
                hide.PlotStyleName = src.PlotStyleName;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // Color-dependent (CTB) drawings don't use named plot styles per layer; nothing to copy.
            }

            return newId;
        }

        // ---------------------------------------------------------------- Unhide

        private static void RunUnhide(Document doc)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;

            var pko = new PromptKeywordOptions("\nUnhide");
            pko.Keywords.Add("All");
            pko.Keywords.Add("Layer");
            pko.Keywords.Add("Pick");
            pko.Keywords.Default = "Pick";
            pko.AllowNone = true;
            pko.AppendKeywordsToMessage = true;
            PromptResult pr = ed.GetKeywords(pko);
            if (pr.Status == PromptStatus.Cancel || pr.Status == PromptStatus.Error) return;
            string mode = pr.Status == PromptStatus.None ? "Pick" : pr.StringResult;

            List<HiddenItem> items;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                items = FindHidden(ed, tr);
                tr.Commit();
            }
            if (items.Count == 0)
            {
                ed.WriteMessage("\nNothing in this drawing was hidden by JHIDE.");
                return;
            }

            List<ObjectId> toRestore;
            switch (mode)
            {
                case "All":
                    toRestore = items.Select(i => i.Id).ToList();
                    break;

                case "Layer":
                    // EDU: LINQ (Select/Distinct/OrderBy...) chains small query steps over a collection.
                    // Here: take each item's layer name, drop duplicates, sort A-Z, make a list.
                    List<string> layers = items.Select(i => i.LayerName).Distinct().OrderBy(n => n).ToList();
                    for (int i = 0; i < layers.Count; i++)
                    {
                        int n = items.Count(it => it.LayerName == layers[i]);
                        ed.WriteMessage($"\n  {i + 1}. {layers[i]} ({n} object(s))");
                    }
                    var pio = new PromptIntegerOptions($"\nLayer number to unhide (1-{layers.Count})")
                    {
                        LowerLimit = 1,
                        UpperLimit = layers.Count
                    };
                    PromptIntegerResult pir = ed.GetInteger(pio);
                    if (pir.Status != PromptStatus.OK) return;
                    string chosen = layers[pir.Value - 1];
                    toRestore = items.Where(i => i.LayerName == chosen).Select(i => i.Id).ToList();
                    break;

                default: // Pick
                    toRestore = PickHidden(doc, items);
                    break;
            }

            if (toRestore.Count == 0) return;

            int restored = 0, skippedLocked = 0, missingLayer = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var layerTable = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);

                foreach (ObjectId id in toRestore)
                {
                    var ent = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    var curLayer = (LayerTableRecord)tr.GetObject(ent.LayerId, OpenMode.ForRead);
                    if (curLayer.IsLocked) { skippedLocked++; continue; }

                    string? original = ReadOriginalLayer(ent);
                    // Fallback if the original layer was renamed or purged: strip the suffix.
                    if (original == null || !layerTable.Has(original))
                    {
                        string stripped = curLayer.Name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)
                            ? curLayer.Name[..^Suffix.Length] // EDU: [..^n] is a C# range: the string minus its last n characters.
                            : curLayer.Name;
                        original = layerTable.Has(stripped) ? stripped : null;
                    }
                    if (original == null) { missingLayer++; continue; }

                    ent.UpgradeOpen();
                    ent.LayerId = layerTable[original];
                    // A buffer holding only the app name removes that app's XData from the object.
                    ent.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName));
                    restored++;
                }

                tr.Commit();
            }

            ed.Regen();
            ed.WriteMessage($"\nJHIDE: restored {restored} object(s) to their original layers.");
            if (skippedLocked > 0) ed.WriteMessage($"\n  {skippedLocked} on locked layers, skipped.");
            if (missingLayer > 0) ed.WriteMessage($"\n  {missingLayer} skipped: original layer no longer exists.");
        }

        // Frozen objects can't be selected, so Pick thaws the -HIDE layers, lets you select,
        // then freezes back only the layers it thawed.
        private static List<ObjectId> PickHidden(Document doc, List<HiddenItem> items)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;
            var thawed = new List<ObjectId>();

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId layerId in items.Select(i => i.LayerId).Distinct())
                {
                    var ltr = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForRead);
                    if (!ltr.IsFrozen) continue;
                    ltr.UpgradeOpen();
                    ltr.IsFrozen = false;
                    thawed.Add(layerId);
                }
                tr.Commit();
            }
            ed.Regen();

            // EDU: try/finally guarantees the "finally" block runs even if the user presses Esc
            // or something throws, so the layers always get re-frozen.
            try
            {
                var pso = new PromptSelectionOptions { MessageForAdding = "\nSelect hidden objects to restore: " };
                // Filter by our XData app name: only objects JHIDE hid can be selected.
                var filter = new SelectionFilter(new[]
                {
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName)
                });
                PromptSelectionResult psr = ed.GetSelection(pso, filter);
                return psr.Status == PromptStatus.OK
                    ? psr.Value.GetObjectIds().ToList()
                    : new List<ObjectId>();
            }
            finally
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId layerId in thawed)
                    {
                        if (layerId == db.Clayer) continue;
                        var ltr = (LayerTableRecord)tr.GetObject(layerId, OpenMode.ForWrite);
                        ltr.IsFrozen = true;
                    }
                    tr.Commit();
                }
                ed.Regen();
            }
        }

        // ---------------------------------------------------------------- Count

        private static void RunCount(Document doc)
        {
            Database db = doc.Database;
            Editor ed = doc.Editor;

            List<HiddenItem> items;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                items = FindHidden(ed, tr);
                tr.Commit();
            }

            ed.WriteMessage($"\nJHIDE: {items.Count} hidden object(s) in this drawing.");
            // EDU: GroupBy splits a list into buckets by a key (here the layer name); each group
            // has .Key and can be counted or grouped again, like a pivot table.
            foreach (var byLayer in items.GroupBy(i => i.LayerName).OrderBy(g => g.Key))
            {
                string breakdown = string.Join(", ",
                    byLayer.GroupBy(i => i.Type?.ToString() ?? "Other")
                           .Select(g => $"{g.Key} {g.Count()}"));
                ed.WriteMessage($"\n  {byLayer.Key}: {byLayer.Count()} ({breakdown})");
            }
        }

        // ---------------------------------------------------------------- Helpers

        // Finds every object carrying JHIDE XData, in model space and all paper space layouts.
        private static List<HiddenItem> FindHidden(Editor ed, Transaction tr)
        {
            var result = new List<HiddenItem>();

            // EDU: SelectAll is the .NET version of (ssget "X"): it searches the whole drawing,
            // including objects on frozen or off layers, which is exactly where hidden objects sit.
            // The filter runs inside AutoCAD, so only tagged objects come back and we open just those,
            // instead of opening every object in every layout to check its XData.
            var filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName)
            });
            PromptSelectionResult psr = ed.SelectAll(filter);

            // EDU: When nothing matches, SelectAll reports Error rather than OK with an empty set,
            // so any status other than OK means "no hidden objects" here.
            if (psr.Status != PromptStatus.OK) return result;

            foreach (ObjectId id in psr.Value.GetObjectIds())
            {
                var ent = (Entity)tr.GetObject(id, OpenMode.ForRead);
                result.Add(new HiddenItem(id, ent.LayerId, ent.Layer, Categorize(ent)));
            }
            return result;
        }

        private static string? ReadOriginalLayer(Entity ent)
        {
            using ResultBuffer? rb = ent.GetXDataForApplication(AppName);
            if (rb == null) return null;
            // First value is the app name (1001); the next string (1000) is the original layer.
            foreach (TypedValue tv in rb)
                if (tv.TypeCode == (int)DxfCode.ExtendedDataAsciiString) return tv.Value as string;
            return null;
        }

        // XData can only use app names registered in the drawing's RegApp table.
        private static void EnsureRegApp(Database db, Transaction tr)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(AppName)) return;
            rat.UpgradeOpen();
            var rec = new RegAppTableRecord { Name = AppName };
            rat.Add(rec);
            tr.AddNewlyCreatedDBObject(rec, true);
        }

        // EDU: A switch expression with type patterns: the first matching line wins, so order matters.
        // Leader inherits from Curve in the AutoCAD API, so it must be checked before Curve.
        private static HideTypes? Categorize(Entity ent) => ent switch
        {
            CivilDb.CogoPoint => HideTypes.Points,
            DBText or MText => HideTypes.Text,
            Leader or MLeader => HideTypes.Leaders,
            Curve => HideTypes.Linework, // Line, Arc, Circle, Ellipse, Spline, all polylines
            _ => null
        };

        // DXF names are the type names AutoCAD's selection filter understands.
        // Comma-separated names in one filter value mean "any of these".
        private static SelectionFilter BuildTypeFilter(HideTypes types)
        {
            var names = new List<string>();
            if ((types & HideTypes.Points) != 0) names.Add("AECC_COGO_POINT");
            if ((types & HideTypes.Text) != 0) names.Add("TEXT,MTEXT");
            if ((types & HideTypes.Linework) != 0) names.Add("LINE,ARC,CIRCLE,ELLIPSE,SPLINE,LWPOLYLINE,POLYLINE");
            if ((types & HideTypes.Leaders) != 0) names.Add("LEADER,MULTILEADER");

            return new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, string.Join(",", names))
            });
        }

        private static string Describe(HideTypes types) =>
            types == HideTypes.None ? "none"
            : types == HideTypes.All ? "all"
            : types.ToString(); // [Flags] enums print as "Points, Text"
    }
}
