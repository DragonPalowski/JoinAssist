using System;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense;
using System.Threading;
using System.Threading.Tasks;

namespace JoinAssist
{
    [Export(typeof(IWpfTextViewCreationListener))]
    [Name("JoinAssist.Editor")]
    [ContentType("text")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    public sealed class JoinEditorProvider : IWpfTextViewCreationListener
    {
        [Import] public ITextDocumentFactoryService Documents = null;
        [Import(AllowDefault=true)] public IVsEditorAdaptersFactoryService Adapters = null;
        [Import(AllowDefault=true)] public ICompletionBroker CompletionBroker = null;
        public void TextViewCreated(IWpfTextView view)
        {
            if(IsSql(view,Documents) && !view.Properties.ContainsProperty(typeof(JoinEditorController)))
                view.Properties.AddProperty(typeof(JoinEditorController),new JoinEditorController(view,Adapters,CompletionBroker));
        }
        internal static bool IsSql(ITextView view,ITextDocumentFactoryService documents)
        {
            ITextDocument doc;
            if(view.TextDataModel.ContentType.TypeName.IndexOf("sql",StringComparison.OrdinalIgnoreCase)>=0)return true;
            return documents!=null && documents.TryGetTextDocument(view.TextBuffer,out doc) && string.Equals(Path.GetExtension(doc.FilePath),".sql",StringComparison.OrdinalIgnoreCase);
        }
    }
    internal sealed class JoinEditorController : IDisposable
    {
        internal static event Action WorkspaceRequested;
        readonly IWpfTextView view;
        readonly AutomaticCompletion automatic;
        bool disposed,busy;
        CancellationTokenSource toolCancel;
        Window toolDialog;
        internal bool IsDisposed { get { return disposed; } }
        internal string LastStatus { get; private set; }
        internal string DiagnosticStatus {get{return LastStatus+Environment.NewLine+automatic.Describe();}}
        internal static JoinEditorController FromView(IWpfTextView view)
        {
            JoinEditorController editor;
            return view!=null && !view.IsClosed && view.Properties.TryGetProperty(typeof(JoinEditorController),out editor) && !editor.IsDisposed?editor:null;
        }
        internal JoinEditorController(IWpfTextView textView,IVsEditorAdaptersFactoryService adapters,ICompletionBroker broker)
        {
            view=textView;LastStatus=PreferenceStore.Initialize()??"JoinAssist pronto.";
            automatic=new AutomaticCompletion(view,adapters,broker,text=>LastStatus=text);
            view.Closed+=OnClosed;
            view.VisualElement.PreviewKeyDown+=OnWorkspaceKey;
        }
        void OnWorkspaceKey(object sender,KeyEventArgs e){if(PreferenceStore.Read.QuickActionsShortcut && e.Key==Key.P && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt)){e.Handled=true;WorkspaceRequested?.Invoke();}}
        internal WorkflowContext CaptureWorkflow(Func<bool> stillActive,Func<string,SsmsConnection> connect=null)
        {
            if(disposed || view.IsClosed || view.Selection.SelectedSpans.Count>1)throw new InvalidOperationException("Usa una sola selezione in una query aperta.");
            var snapshot=view.TextBuffer.CurrentSnapshot;int caret=view.Caret.Position.BufferPosition.Position;
            int start=view.Selection.IsEmpty?caret:view.Selection.StreamSelectionSpan.SnapshotSpan.Start.Position;
            int length=view.Selection.IsEmpty?0:view.Selection.StreamSelectionSpan.SnapshotSpan.Length;
            var result=new WorkflowContext{Sql=snapshot.GetText(),Selected=snapshot.GetText(start,length),Caret=caret};
            try{result.Connection=(connect??new Func<string,SsmsConnection>(SsmsConnection.Capture))(result.Sql);}catch(InvalidOperationException){}
            result.Insert=(sql,replace,fields)=>{
                if(disposed || view.IsClosed || !stillActive() || !ReferenceEquals(snapshot,view.TextBuffer.CurrentSnapshot) || caret!=view.Caret.Position.BufferPosition.Position)throw new InvalidOperationException("La scheda, il testo o il cursore sono cambiati. Premi Aggiorna dalla query e rigenera l'anteprima.");
                int currentStart=view.Selection.IsEmpty?caret:view.Selection.StreamSelectionSpan.SnapshotSpan.Start.Position;
                int currentLength=view.Selection.IsEmpty?0:view.Selection.StreamSelectionSpan.SnapshotSpan.Length;
                if(start!=currentStart || length!=currentLength)throw new InvalidOperationException("La selezione è cambiata: rigenera l'anteprima.");
                result.Check();int offset=replace?0:start,amount=replace?snapshot.Length:length;
                using(var edit=view.TextBuffer.CreateEdit()){if(!edit.Replace(offset,amount,sql)||edit.Apply()==snapshot)throw new InvalidOperationException("Modifica annullata dall'editor.");}
                view.Caret.MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot,offset+sql.Length));view.Selection.Clear();automatic.StartFields(offset,fields);view.VisualElement.Focus();LastStatus="Azione inserita, non eseguita · Ctrl+Z per annullare";
            };return result;
        }
        internal void Suggest(){if(!disposed)automatic.RequestCompletion();}
        internal bool ConfirmExecution(Func<bool> active,Func<string,Tuple<Func<bool>,bool>> identity=null,Func<ExecutionReview,bool,bool> confirm=null)
        {
            if(disposed || view.IsClosed)return false;
            var snapshot=view.TextBuffer.CurrentSnapshot;bool selected=!view.Selection.IsEmpty;
            int start=selected?view.Selection.StreamSelectionSpan.SnapshotSpan.Start.Position:0;
            int length=selected?view.Selection.StreamSelectionSpan.SnapshotSpan.Length:snapshot.Length;
            string text=snapshot.GetText();var review=ExecutionSafety.Analyze(text.Substring(start,length),start,1+text.Substring(0,start).Count(c=>c=='\n'));
            bool box=selected && view.Selection.Mode==TextSelectionMode.Box;
            string selectionText=selected?string.Join(";",view.Selection.SelectedSpans.Select(s=>s.Start.Position+":"+s.Length)):null;
            if(box)review.Uncertainty="Selezione rettangolare: il testo effettivo non può essere verificato con certezza.";
            Func<bool> connection;
            if(identity!=null){var captured=identity(text);connection=captured.Item1;if(captured.Item2)review.Uncertainty="Modalità SQLCMD o multiserver: sostituzioni, file inclusi e destinazioni richiedono verifica manuale.";}
            else {bool special;connection=SsmsConnection.ExecutionCheck(text,out special);if(special)review.Uncertainty="Modalità SQLCMD o multiserver: sostituzioni, file inclusi e destinazioni richiedono verifica manuale.";}
            Func<bool> current=()=>!disposed && !view.IsClosed && active() && ReferenceEquals(snapshot,view.TextBuffer.CurrentSnapshot) && connection() && selected==!view.Selection.IsEmpty && (!selected || start==view.Selection.StreamSelectionSpan.SnapshotSpan.Start.Position && length==view.Selection.StreamSelectionSpan.SnapshotSpan.Length && box==(view.Selection.Mode==TextSelectionMode.Box) && selectionText==string.Join(";",view.Selection.SelectedSpans.Select(s=>s.Start.Position+":"+s.Length)));
            bool allowed=ExecutionSafety.Allow(review,value=>{
                if(confirm!=null)return confirm(value,selected);
                var dialog=new ExecutionSafetyDialog(value,selected);UiTheme.Owner(dialog);bool accepted=dialog.ShowDialog()==true;
                if(dialog.Navigate!=null && ReferenceEquals(snapshot,view.TextBuffer.CurrentSnapshot) && active())
                {
                    var finding=dialog.Navigate;var span=new SnapshotSpan(snapshot,finding.Offset,Math.Min(finding.Length,snapshot.Length-finding.Offset));
                    view.Selection.Select(span,false);view.Caret.MoveTo(span.Start);view.ViewScroller.EnsureSpanVisible(span);view.VisualElement.Focus();
                }
                return accepted;
            },current);
            if(!allowed)LastStatus="Esecuzione annullata dal controllo JoinAssist. Verifica query e selezione, poi riprova.";
            return allowed;
        }
        internal SsmsConnection CaptureForRules(){if(disposed || view.IsClosed)throw new InvalidOperationException("Nessuna query SQL attiva.");return SsmsConnection.Capture(view.TextBuffer.CurrentSnapshot.GetText());}
        internal void Refresh(){if(!disposed)automatic.RefreshMetadata();}
        internal async void SchemaTool(bool expand)
        {
            if(busy || disposed || view.IsClosed)return;
            busy=true;var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(20));toolCancel=cancel;
            SsmsConnection capture=null;
            try
            {
                view.VisualElement.Focus();
                var snapshot=view.TextBuffer.CurrentSnapshot;string sql=snapshot.GetText();int caret=view.Caret.Position.BufferPosition.Position;
                capture=SsmsConnection.Capture(sql);LastStatus="Lettura dei metadati…";
                var expansion=expand?await Task.Run(()=>StarExpansion.Create(sql,caret)):null;
                var context=expand?expansion.Context:await Task.Run(()=>SqlAnalysis.ReadScope(sql,caret));
                string[] reference=expand?null:await Task.Run(()=>SchemaInspector.ReferenceAt(sql,caret));
                if(expand)
                {
                    var columns=await Task.Run(()=>expansion.LoadAsync(capture.Connection,cancel.Token,capture.CacheScope));
                    capture.Dispose();
                    if(!view.HasAggregateFocus)throw new InvalidOperationException("La scheda attiva è cambiata. Riapri il comando nella query desiderata.");
                    EnsureToolCurrent(snapshot,caret,capture);
                    var dialog=new StarDialog(columns);toolDialog=dialog;UiTheme.Owner(dialog);
                    if(dialog.ShowDialog()==true)
                    {
                        EnsureToolCurrent(snapshot,caret,capture);
                        using(var edit=view.TextBuffer.CreateEdit())
                        {
                            if(!edit.Replace(context.ReplaceStart,context.ReplaceLength,dialog.Insertion) || edit.Apply()==snapshot)throw new InvalidOperationException("Modifica annullata dall'editor.");
                        }
                        view.Caret.MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot,context.ReplaceStart+dialog.Insertion.Length));
                        LastStatus="Colonne inserite · Ctrl+Z per annullare";
                    }
                }
                else
                {
                    var objects=await Task.Run(()=>SchemaInspector.LoadAsync(capture.Connection,context,reference,cancel.Token,capture.CacheScope));
                    capture.Dispose();
                    if(!view.HasAggregateFocus)throw new InvalidOperationException("La scheda attiva è cambiata. Riapri il comando nella query desiderata.");
                    EnsureToolCurrent(snapshot,caret,capture);
                    if(objects.Count==0)throw new InvalidOperationException("Nessuna tabella risolvibile nel punto corrente. Posiziona il cursore su una tabella, un alias o una colonna.");
                    toolDialog=new ObjectInfoDialog(objects);UiTheme.Owner(toolDialog);toolDialog.ShowDialog();LastStatus="Informazioni aggiornate.";
                }
            }
            catch(OperationCanceledException){LastStatus="Lettura annullata o tempo di attesa scaduto.";}
            catch(Exception ex)
            {
                LastStatus=ex is InvalidOperationException?ex.Message:"Lettura dei metadati non riuscita ("+ex.GetType().Name+").";
                if(!disposed)MessageBox.Show(LastStatus,"JoinAssist",MessageBoxButton.OK,MessageBoxImage.Information);
            }
            finally{toolDialog=null;if(capture!=null)capture.Dispose();if(ReferenceEquals(toolCancel,cancel))toolCancel=null;cancel.Dispose();busy=false;if(!disposed && !view.IsClosed)view.VisualElement.Focus();}
        }
        internal async void DeleteDependencies()
        {
            if(busy || disposed || view.IsClosed)return;
            busy=true;var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(30));toolCancel=cancel;SsmsConnection capture=null;
            try
            {
                view.VisualElement.Focus();
                if(!view.Selection.IsEmpty)throw new InvalidOperationException("Deseleziona il testo e posiziona il cursore nella DELETE con WHERE da preparare.");
                var snapshot=view.TextBuffer.CurrentSnapshot;string sql=snapshot.GetText();int caret=view.Caret.Position.BufferPosition.Position;
                var request=await Task.Run(()=>DeleteRequest.Create(sql,caret));
                capture=SsmsConnection.Capture(sql);LastStatus="Lettura delle dipendenze DELETE (solo metadati)…";
                var plan=await Task.Run(()=>DeletePlanner.LoadAsync(capture.Connection,request,cancel.Token));capture.Dispose();
                if(!view.HasAggregateFocus)throw new InvalidOperationException("La scheda attiva è cambiata. Riapri il comando nella query desiderata.");
                EnsureToolCurrent(snapshot,caret,capture);
                var dialog=new DeletePlanDialog(plan);toolDialog=dialog;UiTheme.Owner(dialog);
                if(dialog.ShowDialog()==true && plan.Ready)
                {
                    InsertDeletePlan(snapshot,caret,capture,request,plan);
                }
                else LastStatus=plan.Ready?"Piano DELETE annullato: nessuna modifica.":"Piano DELETE non generato: "+string.Join("; ",plan.Problems);
            }
            catch(OperationCanceledException){LastStatus="Piano DELETE annullato o tempo di attesa scaduto.";}
            catch(Exception ex)
            {
                LastStatus=ex is InvalidOperationException?ex.Message:"Piano DELETE non disponibile ("+ex.GetType().Name+").";
                if(!disposed)MessageBox.Show(LastStatus,"JoinAssist",MessageBoxButton.OK,MessageBoxImage.Information);
            }
            finally{toolDialog=null;capture?.Dispose();if(ReferenceEquals(toolCancel,cancel))toolCancel=null;cancel.Dispose();busy=false;if(!disposed && !view.IsClosed)view.VisualElement.Focus();}
        }
        internal void InsertDeletePlan(ITextSnapshot snapshot,int caret,SsmsConnection capture,DeleteRequest request,DeletePlan plan)
        {
            EnsureToolCurrent(snapshot,caret,capture);
            if(!plan.Ready || !string.Equals(snapshot.GetText().Substring(request.Start,request.Length),request.Original,StringComparison.Ordinal))
                throw new InvalidOperationException("Il piano non è pronto o la DELETE è cambiata. Riapri il comando.");
            using(var edit=view.TextBuffer.CreateEdit())
            {if(!edit.Replace(request.Start,request.Length,plan.Script) || edit.Apply()==snapshot)throw new InvalidOperationException("Modifica annullata dall'editor.");}
            view.Caret.MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot,request.Start));
            LastStatus="Script DELETE di prova inserito, non eseguito · termina con ROLLBACK · Ctrl+Z per annullare";
        }
        void EnsureToolCurrent(ITextSnapshot snapshot,int caret,SsmsConnection capture)
        {
            if(disposed || view.IsClosed || !ReferenceEquals(snapshot,view.TextBuffer.CurrentSnapshot) || view.Caret.Position.BufferPosition.Position!=caret)
                throw new InvalidOperationException("La query o il cursore sono cambiati. Riapri il comando.");
            string reason=capture.InvalidationReason();if(reason!=null)throw new InvalidOperationException(reason);
        }
        internal void OpenJoin()
        {
            if (busy || disposed || view.IsClosed) return;
            busy = true;
            SsmsConnection capture = null;
            try
            {
                view.VisualElement.Focus();
                if (!view.Selection.IsEmpty) throw new InvalidOperationException("Deseleziona il testo e posiziona il cursore nel punto in cui vuoi aggiungere il JOIN.");
                var snapshot = view.TextBuffer.CurrentSnapshot;
                int caret = view.Caret.Position.BufferPosition.Position;
                var context = QueryAnalyzer.Analyze(snapshot.GetText(), caret);
                capture = SsmsConnection.Capture(snapshot.GetText());
                var dialog = new JoinDialog(capture, context);
                var handle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                if (handle != IntPtr.Zero) new System.Windows.Interop.WindowInteropHelper(dialog).Owner = handle;
                if (dialog.ShowDialog() == true)
                {
                    if (view.IsClosed || !string.Equals(view.TextBuffer.CurrentSnapshot.GetText(), snapshot.GetText(), StringComparison.Ordinal))
                        throw new InvalidOperationException("Il testo della query è cambiato o la scheda è stata chiusa (JA-CONTEXT-01). Riapri i suggerimenti.");
                    var reason = capture.InvalidationReason();
                    if (reason != null) throw new InvalidOperationException(reason);
                    snapshot = view.TextBuffer.CurrentSnapshot;
                    view.VisualElement.Focus();
                    var insertion = JoinBuilder.InsertText(context, dialog.Selected, dialog.JoinKind, snapshot.GetText());
                    using (var edit = view.TextBuffer.CreateEdit())
                    {
                        if (!edit.Replace(context.ReplaceStart, context.ReplaceLength, insertion))
                            throw new InvalidOperationException("Il punto di inserimento non è modificabile.");
                        var applied = edit.Apply();
                        if (applied == snapshot) throw new InvalidOperationException("SSMS ha annullato la modifica. Riprova in una query modificabile.");
                    }
                    view.Caret.MoveTo(new SnapshotPoint(view.TextBuffer.CurrentSnapshot, context.ReplaceStart + insertion.Length));
                    view.VisualElement.Focus();
                }
            }
            catch (Exception ex)
            {
                while (ex is System.Reflection.TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
                // No connection strings, credentials, SQL text or server error messages go to a log.
                string message = ex is InvalidOperationException || ex is ArgumentException ? ex.Message :
                    "Impossibile completare l'operazione (" + ex.GetType().Name + "). Il testo della query non è stato modificato.";
                LastStatus=message;
                MessageBox.Show(message, "JoinAssist", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            finally { if (capture != null) capture.Dispose(); busy = false; }
        }
        void OnClosed(object sender,EventArgs e){Dispose();}
        public void Dispose()
        {
            if(disposed)return;disposed=true;toolCancel?.Cancel();toolDialog?.Close();automatic.Dispose();view.Closed-=OnClosed;view.VisualElement.PreviewKeyDown-=OnWorkspaceKey;
            view.Properties.RemoveProperty(typeof(JoinEditorController));
        }
    }
}
