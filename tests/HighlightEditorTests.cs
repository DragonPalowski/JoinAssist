using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Reflection;
using JoinAssist;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

static class HighlightEditorTests
{
    static int checks;
    static void Check(bool ok, string label) { checks++; if (!ok) throw new Exception("Editor highlights: " + label); }

    internal static void Run(Assembly plugin)
    {
        var provider = typeof(HighlightTaggerProvider);
        Check(provider.GetCustomAttributes(typeof(ExportAttribute), false).Cast<ExportAttribute>().Single().ContractType == typeof(IViewTaggerProvider), "view tagger exported");
        Check(provider.GetCustomAttributes(typeof(TagTypeAttribute), false).Cast<TagTypeAttribute>().Single().TagTypes == typeof(TextMarkerTag), "text marker tags");
        Check(provider.GetCustomAttributes(typeof(ContentTypeAttribute), false).Cast<ContentTypeAttribute>().Single().ContentTypes == "text", "same SQL view filter as completion");
        Check(provider.GetCustomAttributes(typeof(TextViewRoleAttribute), false).Cast<TextViewRoleAttribute>().Single().TextViewRoles == PredefinedTextViewRoles.Document, "document views only");

        var tagger = plugin.GetType("JoinAssist.HighlightTagger", true);
        var names = new[] { "OccurrenceFormat", "DefinitionFormat", "PairFormat", "UnmatchedFormat" }
            .Select(n => (string)tagger.GetField(n, BindingFlags.Static | BindingFlags.NonPublic).GetValue(null)).ToList();
        var formats = new[] { typeof(OccurrenceFormatDefinition), typeof(DefinitionFormatDefinition), typeof(PairFormatDefinition), typeof(UnmatchedFormatDefinition) };
        for (int i = 0; i < formats.Length; i++)
        {
            var type = formats[i];
            Check(type.GetCustomAttributes(typeof(ExportAttribute), false).Cast<ExportAttribute>().Single().ContractType == typeof(EditorFormatDefinition), type.Name + " exported");
            Check(type.GetCustomAttributes(typeof(NameAttribute), false).Cast<NameAttribute>().Single().Name == names[i], type.Name + " name used by its tag");
            Check(type.GetCustomAttributes(typeof(UserVisibleAttribute), false).Cast<UserVisibleAttribute>().Single().UserVisible, type.Name + " color editable in Fonts and Colors");
            var format = (MarkerFormatDefinition)Activator.CreateInstance(type);
            var values = format.CreateResourceDictionary();
            var fill = values[MarkerFormatDefinition.FillId] as System.Windows.Media.Brush;
            var border = values[MarkerFormatDefinition.BorderId] as System.Windows.Media.Pen;
            Check(format.DisplayName.StartsWith("JoinAssist - ", StringComparison.Ordinal) && fill != null && fill.IsFrozen && border != null && border.IsFrozen, type.Name + " visible frozen defaults");
        }
        Check(names.Distinct().Count() == 4, "four distinct styles");

        var compute = tagger.GetMethod("Compute", BindingFlags.Static | BindingFlags.NonPublic);
        Func<string, int, bool, bool, IReadOnlyList<HighlightSpan>> run = (sql, caret, occurrences, pairs) => (IReadOnlyList<HighlightSpan>)compute.Invoke(null, new object[] { sql, caret, caret, 0, occurrences, pairs });
        string text = "SELECT o.Id FROM Orders o WHERE (o.Id = 1)";
        Check(run(text, text.IndexOf('(') + 1, false, false).Count == 0, "both settings off: no marks");
        Check(run(text, text.IndexOf('(') + 1, false, true).All(s => s.Kind == HighlightKind.Pair) && run(text, text.IndexOf('(') + 1, false, true).Count == 2, "parenthesis pair only");
        Check(run(text, text.IndexOf("o.") + 1, true, false).Count == 3, "alias occurrences only");
        Check(run(null, 0, true, true).Count == 0, "analysis failure leaves no marks");
        Console.WriteLine("PASS: " + checks + " editor highlight checks (tagger export, Fonts and Colors entries, settings switches and failure isolation).");
    }
}
