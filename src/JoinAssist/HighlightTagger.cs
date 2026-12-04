using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace JoinAssist
{
    [Export(typeof(IViewTaggerProvider))]
    [Name("JoinAssist.Highlights")]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    [TagType(typeof(TextMarkerTag))]
    public sealed class HighlightTaggerProvider : IViewTaggerProvider
    {
        [Import] public ITextDocumentFactoryService Documents = null;
        public ITagger<T> CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag
        {
            var view = textView as IWpfTextView;
            if (view == null || view.IsClosed || buffer != view.TextBuffer || !JoinEditorProvider.IsSql(view, Documents)) return null;
            // One tagger per view, shared by every consumer; it unsubscribes when the view closes.
            return view.Properties.GetOrCreateSingletonProperty(typeof(HighlightTagger), () => new HighlightTagger(view)) as ITagger<T>;
        }
    }

    // Marks the same name/alias and the matching parenthesis or keyword pair at the caret.
    // Analysis runs off the UI thread on a copy of the text; results for an old caret are dropped.
    internal sealed class HighlightTagger : ITagger<TextMarkerTag>
    {
        internal const string OccurrenceFormat = "JoinAssist.Highlight.Occurrence";
        internal const string DefinitionFormat = "JoinAssist.Highlight.Definition";
        internal const string PairFormat = "JoinAssist.Highlight.Pair";
        internal const string UnmatchedFormat = "JoinAssist.Highlight.Unmatched";
        static readonly TextMarkerTag[] tags = { new TextMarkerTag(OccurrenceFormat), new TextMarkerTag(DefinitionFormat), new TextMarkerTag(PairFormat), new TextMarkerTag(UnmatchedFormat) };
        static readonly IReadOnlyList<HighlightSpan> none = new HighlightSpan[0];

        readonly IWpfTextView view;
        readonly DispatcherTimer timer;
        ITextSnapshot source;
        IReadOnlyList<HighlightSpan> spans = none;
        int generation;
        bool running, again, closed;
        public event EventHandler<SnapshotSpanEventArgs> TagsChanged;

        internal HighlightTagger(IWpfTextView textView)
        {
            view = textView;
            timer = new DispatcherTimer(DispatcherPriority.Background, view.VisualElement.Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += OnTick;
            view.Caret.PositionChanged += OnCaret;
            view.Selection.SelectionChanged += OnSelection;
            view.TextBuffer.Changed += OnText;
            view.Closed += OnClosed;
            PreferenceStore.Changed += OnPreferences;
            Schedule();
        }

        internal IReadOnlyList<HighlightSpan> Current { get { return spans; } }

        void OnCaret(object sender, CaretPositionChangedEventArgs e) { Schedule(); }
        void OnSelection(object sender, EventArgs e) { Schedule(); }
        void OnText(object sender, TextContentChangedEventArgs e) { Schedule(); }
        void OnPreferences(object sender, EventArgs e)
        {
            if (closed) return;
            if (view.VisualElement.Dispatcher.CheckAccess()) Schedule();
            else view.VisualElement.Dispatcher.BeginInvoke(new Action(Schedule));
        }

        void Schedule()
        {
            if (closed) return;
            timer.Stop(); timer.Start();
        }

        void OnTick(object sender, EventArgs e)
        {
            timer.Stop();
            if (closed || view.IsClosed) return;
            if (running) { again = true; return; }
            var preferences = PreferenceStore.Read;
            bool occurrences = preferences.HighlightOccurrences, pairs = preferences.HighlightPairs;
            var snapshot = view.TextBuffer.CurrentSnapshot;
            int request = ++generation;
            if (!occurrences && !pairs || snapshot.Length > SqlHighlights.MaxLength) { Publish(snapshot, none); return; }
            int caret = view.Caret.Position.BufferPosition.TranslateTo(snapshot, PointTrackingMode.Positive).Position;
            int selectionStart = caret, selectionLength = 0;
            if (!view.Selection.IsEmpty)
            {
                if (view.Selection.Mode != TextSelectionMode.Stream || view.Selection.SelectedSpans.Count != 1) occurrences = false;
                else
                {
                    var selected = view.Selection.StreamSelectionSpan.SnapshotSpan.TranslateTo(snapshot, SpanTrackingMode.EdgeExclusive);
                    selectionStart = selected.Start.Position; selectionLength = selected.Length;
                }
            }
            string text = snapshot.GetText();
            running = true;
            Task.Run(() => Compute(text, caret, selectionStart, selectionLength, occurrences, pairs)).ContinueWith(task =>
            {
                var result = task.Status == TaskStatus.RanToCompletion ? task.Result : none;
                view.VisualElement.Dispatcher.BeginInvoke(new Action(() =>
                {
                    running = false;
                    if (closed) return;
                    if (request == generation && !view.IsClosed) Publish(snapshot, result);
                    if (again) { again = false; Schedule(); }
                }));
            }, TaskScheduler.Default);
        }

        internal static IReadOnlyList<HighlightSpan> Compute(string text, int caret, int selectionStart, int selectionLength, bool occurrences, bool pairs)
        {
            var result = new List<HighlightSpan>();
            // A highlight is a hint: any analysis failure leaves the editor without marks, never broken.
            try { if (pairs) result.AddRange(SqlHighlights.Pairs(text, caret)); }
            catch (Exception) { }
            try { if (occurrences) result.AddRange(SqlHighlights.Occurrences(text, caret, selectionStart, selectionLength)); }
            catch (Exception) { }
            return result;
        }

        void Publish(ITextSnapshot snapshot, IReadOnlyList<HighlightSpan> result)
        {
            bool had = spans.Count > 0;
            source = snapshot; spans = result;
            if (!had && result.Count == 0) return;
            var current = view.TextBuffer.CurrentSnapshot;
            TagsChanged?.Invoke(this, new SnapshotSpanEventArgs(new SnapshotSpan(current, 0, current.Length)));
        }

        public IEnumerable<ITagSpan<TextMarkerTag>> GetTags(NormalizedSnapshotSpanCollection requested)
        {
            var list = spans; var from = source;
            if (list.Count == 0 || from == null || requested == null || requested.Count == 0) yield break;
            var target = requested[0].Snapshot;
            if (target.TextBuffer != from.TextBuffer) yield break;
            foreach (var item in list)
            {
                if (item.Start < 0 || item.Start + item.Length > from.Length) continue;
                var span = new SnapshotSpan(from, item.Start, item.Length);
                if (from != target) span = span.TranslateTo(target, SpanTrackingMode.EdgeExclusive);
                if (span.IsEmpty || !requested.IntersectsWith(span)) continue;
                yield return new TagSpan<TextMarkerTag>(span, tags[(int)item.Kind]);
            }
        }

        void OnClosed(object sender, EventArgs e)
        {
            closed = true; generation++; timer.Stop(); timer.Tick -= OnTick;
            view.Caret.PositionChanged -= OnCaret;
            view.Selection.SelectionChanged -= OnSelection;
            view.TextBuffer.Changed -= OnText;
            view.Closed -= OnClosed;
            PreferenceStore.Changed -= OnPreferences;
            spans = none;
        }
    }

    // Colors are listed in Tools → Options → Environment → Fonts and Colors (Text Editor),
    // where foreground is the border and background the fill. Defaults read on light and dark themes.
    static class HighlightColors
    {
        internal static SolidColorBrush Brush(byte a, byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b)); brush.Freeze(); return brush; }
        internal static Pen Pen(byte r, byte g, byte b) { var pen = new Pen(Brush(0xFF, r, g, b), 1.2); pen.Freeze(); return pen; }
    }

    [Export(typeof(EditorFormatDefinition))]
    [Name(HighlightTagger.OccurrenceFormat)]
    [UserVisible(true)]
    public sealed class OccurrenceFormatDefinition : MarkerFormatDefinition
    {
        public OccurrenceFormatDefinition()
        {
            DisplayName = "JoinAssist - Occorrenze (stesso nome o alias)";
            Fill = HighlightColors.Brush(0x55, 0x33, 0x99, 0xFF); Border = HighlightColors.Pen(0x2F, 0x80, 0xED); ZOrder = 5;
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [Name(HighlightTagger.DefinitionFormat)]
    [UserVisible(true)]
    public sealed class DefinitionFormatDefinition : MarkerFormatDefinition
    {
        public DefinitionFormatDefinition()
        {
            DisplayName = "JoinAssist - Definizione (alias, variabile, temporanea)";
            Fill = HighlightColors.Brush(0x66, 0xFF, 0xB3, 0x00); Border = HighlightColors.Pen(0xD9, 0x8C, 0x00); ZOrder = 5;
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [Name(HighlightTagger.PairFormat)]
    [UserVisible(true)]
    public sealed class PairFormatDefinition : MarkerFormatDefinition
    {
        public PairFormatDefinition()
        {
            DisplayName = "JoinAssist - Coppia corrispondente (parentesi, BEGIN/END, CASE, transazioni)";
            Fill = HighlightColors.Brush(0x55, 0x2E, 0xB8, 0x72); Border = HighlightColors.Pen(0x2E, 0x9E, 0x60); ZOrder = 5;
        }
    }

    [Export(typeof(EditorFormatDefinition))]
    [Name(HighlightTagger.UnmatchedFormat)]
    [UserVisible(true)]
    public sealed class UnmatchedFormatDefinition : MarkerFormatDefinition
    {
        public UnmatchedFormatDefinition()
        {
            DisplayName = "JoinAssist - Coppia senza corrispondenza";
            Fill = HighlightColors.Brush(0x40, 0xE5, 0x39, 0x35); Border = HighlightColors.Pen(0xE5, 0x39, 0x35); ZOrder = 5;
        }
    }
}
