using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Collections.Generic;
using System.Windows.Controls;
using System.Windows;

class InterfaceStub : RealProxy
{
    readonly Func<IMethodCallMessage, object> handler;
    public object[] OutArguments;
    public readonly Dictionary<string,int> Events = new Dictionary<string,int>();
    public InterfaceStub(Type contract, Func<IMethodCallMessage,object> handle) : base(contract) { handler=handle; }
    public override IMessage Invoke(IMessage raw)
    {
        var call=(IMethodCallMessage)raw;
        try
        {
            if(call.MethodName.StartsWith("add_")||call.MethodName.StartsWith("remove_")) {
                string name=call.MethodName.Substring(call.MethodName.IndexOf('_')+1);if(!Events.ContainsKey(name))Events[name]=0;
                Events[name]+=call.MethodName.StartsWith("add_")?1:-1;
                return new ReturnMessage(null,null,0,call.LogicalCallContext,call);
            }
            var result=handler==null?null:handler(call);
            return new ReturnMessage(result,OutArguments??call.Args,call.ArgCount,call.LogicalCallContext,call);
        }
        catch(Exception ex){return new ReturnMessage(ex,call);}
    }
}
class EditorControllerSmoke
{
    [STAThread] static int Main(string[] args)
    {
        string ide=args[0];string[] dirs={ide,ide+@"\Extensions\Application",ide+@"\CommonExtensions\Microsoft\Editor",ide+@"\PublicAssemblies",ide+@"\PrivateAssemblies",ide+@"\CommonExtensions\Platform\MefHosting",ide+@"\PublicAssemblies\Microsoft.VisualStudio.Threading.17.x"};
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{foreach(var dir in dirs){string f=Path.Combine(dir,new AssemblyName(e.Name).Name+".dll");if(File.Exists(f))return Assembly.LoadFrom(f);}return null;};
        try
        {
            var assembly=Assembly.LoadFrom(Path.GetFullPath(args[1]));var type=assembly.GetType("JoinAssist.AutomaticCompletion",true);
            // Controller construction must not initialize from the real user's preferences file.
            assembly.GetType("JoinAssist.PreferenceStore").GetField("initialized",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,true);
            var ctor=type.GetConstructors(BindingFlags.NonPublic|BindingFlags.Instance).Single();var parameters=ctor.GetParameters();
            var element=new Grid();
            Type viewType=parameters[0].ParameterType;
            var bufferType=viewType.GetInterfaces().SelectMany(i=>i.GetProperties()).Concat(viewType.GetProperties()).First(p=>p.Name=="TextBuffer").PropertyType;
            var caretType=viewType.GetInterfaces().SelectMany(i=>i.GetProperties()).Concat(viewType.GetProperties()).First(p=>p.Name=="Caret").PropertyType;
            var buffer=new InterfaceStub(bufferType,null);var caret=new InterfaceStub(caretType,null);
            var view=new InterfaceStub(viewType,c=>c.MethodName=="get_VisualElement"?(object)element:c.MethodName=="get_TextBuffer"?buffer.GetTransparentProxy():c.MethodName=="get_Caret"?caret.GetTransparentProxy():null);
            var adapterType=parameters[1].ParameterType.GetMethod("GetViewAdapter").ReturnType;
            var add=adapterType.GetMethods().First(m=>m.Name=="AddCommandFilter");var targetType=add.GetParameters()[0].ParameterType;
            int forwarded=0,added=0,removed=0;object controller=null;
            var indenting=type.GetField("Indenting",BindingFlags.NonPublic|BindingFlags.Instance);
            var next=new InterfaceStub(targetType,c=>{
                forwarded++;
                if((bool)indenting.GetValue(controller)!=((uint)c.Args[1]==4))throw new Exception("Tab must be marked as native indentation during forwarding, without marking other commands");
                return 1234;
            });
            InterfaceStub adapter=null;adapter=new InterfaceStub(adapterType,c=>{
                if(c.MethodName=="AddCommandFilter"){added++;adapter.OutArguments=c.Args;adapter.OutArguments[1]=next.GetTransparentProxy();return 0;}
                if(c.MethodName=="RemoveCommandFilter"){removed++;return 0;}
                return 0;
            });
            var factory=new InterfaceStub(parameters[1].ParameterType,c=>c.MethodName=="GetViewAdapter"?adapter.GetTransparentProxy():null);
            var broker=new InterfaceStub(parameters[2].ParameterType,null);
            controller=ctor.Invoke(new object[]{view.GetTransparentProxy(),factory.GetTransparentProxy(),broker.GetTransparentProxy(),new Action<string>(s=>{})});
            var filter=type.GetField("filter",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(controller);
            if(filter==null||added!=1)throw new Exception("Filtro tastiera non agganciato");
            var exec=filter.GetType().GetMethod("Exec");var group=new Guid("1496A755-94DE-11D0-8C3F-00C04FC2AAE2");
            foreach(uint id in new uint[]{1,2,3,4,11,13,103}) {
                var result=(int)exec.Invoke(filter,new object[]{group,id,(uint)0,IntPtr.Zero,IntPtr.Zero});
                if(result!=1234)throw new Exception("Comando editor intercettato con popup chiuso: id="+id+", risultato="+result+", next="+(filter.GetType().GetField("next",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(filter)==null?"null":"presente"));
                if((bool)indenting.GetValue(controller))throw new Exception("Native indentation flag leaked after command forwarding");
            }
            ((IDisposable)controller).Dispose();((IDisposable)controller).Dispose();
            if(removed!=1||forwarded!=7||view.Events.Any(p=>p.Value!=0)||buffer.Events.Any(p=>p.Value!=0)||caret.Events.Any(p=>p.Value!=0))throw new Exception("Rilascio eventi o inoltro comandi errato");
            Console.WriteLine("PASS: controller automatico costruito con editor simulato; 7 comandi normali inoltrati; filtro ed eventi rimossi correttamente. Nessun popup mostrato né connessione aperta.");
            ControllerCommitTests.Run(assembly); DeleteEditorTests.Run(assembly);
            var presentation=assembly.GetType("JoinAssist.ProposalPresentation",true).GetMethod("Template",BindingFlags.NonPublic|BindingFlags.Static);
            var joinTemplate=(DataTemplate)presentation.Invoke(null,null);joinTemplate.Seal();
            var text=(TextBlock)joinTemplate.LoadContent();
            text.DataContext=new JoinAssist.JoinProposal { Target="Users", Source="o", ForeignKeyName="FK_Creator", Predicate="o.CreatedByUserId = Users.Id" };
            text.GetBindingExpression(TextBlock.TextProperty).UpdateTarget();
            var frame=new System.Windows.Threading.DispatcherFrame();
            text.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            if(!text.Text.Contains("\nON o.CreatedByUserId = Users.Id"))throw new Exception("JOIN presentation did not bind the complete relationship: "+text.Text+"; "+text.GetBindingExpression(TextBlock.TextProperty).Status);
            Console.WriteLine("PASS: WPF JOIN template binds the actual predicate and FK name as plain text.");
            UpdateWindow(assembly);
            PreferencesWindow(assembly);
            NativeMenuTests.Run(assembly); WorkflowWindowTests.Run(assembly); WorkflowEditorTests.Run(assembly); HelpTests.Run(assembly); HighlightEditorTests.Run(assembly); RemovalWindowTests.Run(assembly); ExecutionSafetyWindowTests.Run(assembly);
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    static void PreferencesWindow(Assembly assembly)
    {
        var dialog=new JoinAssist.PreferencesDialog();
        dialog.Measure(new Size(dialog.Width,dialog.Height));dialog.Arrange(new Rect(0,0,dialog.Width,dialog.Height));dialog.UpdateLayout();
        var read=typeof(JoinAssist.PreferencesDialog).GetMethod("Read",BindingFlags.NonPublic|BindingFlags.Instance);
        var preferences=(JoinAssist.Preferences)read.Invoke(dialog,null);
        if(preferences.DelayMilliseconds!=220 || !preferences.JoinPaths || !preferences.Automatic || !preferences.InsertIncludeDefaults)throw new Exception("Settings default UI binding");
        if(preferences.SearchTolerance!=JoinAssist.SearchTolerance.Balanced || !preferences.RememberChoices)throw new Exception("Search default UI binding");
        if(!preferences.KeywordCompletion || !preferences.FilterTemplates)throw new Exception("Typing templates default UI binding");
        if(preferences.ExecutionCompletion)throw new Exception("EXEC completion must default off");
        if(!preferences.ExecutionSafety)throw new Exception("Execution safety defaults on");
        var safety=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("executionSafety",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        safety.IsChecked=false;
        if(((JoinAssist.Preferences)read.Invoke(dialog,null)).ExecutionSafety)throw new Exception("Execution safety setting binding");
        safety.IsChecked=true;
        if(!preferences.TemporaryJoins)throw new Exception("General temporary JOIN inference defaults on");
        var temporaryJoins=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("temporaryJoins",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        temporaryJoins.IsChecked=false;if(((JoinAssist.Preferences)read.Invoke(dialog,null)).TemporaryJoins)throw new Exception("Temporary JOIN option binding");temporaryJoins.IsChecked=true;
        if(!preferences.ColumnJoins)throw new Exception("Shared-column JOIN inference defaults on");
        var columnJoins=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("columnJoins",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        columnJoins.IsChecked=false;if(((JoinAssist.Preferences)read.Invoke(dialog,null)).ColumnJoins)throw new Exception("Shared-column JOIN option binding");columnJoins.IsChecked=true;
        if(preferences.DeleteTableLimit!=64 || preferences.DeleteLinkLimit!=256)throw new Exception("DELETE limits retain previous defaults");
        var deleteTables=(TextBox)typeof(JoinAssist.PreferencesDialog).GetField("deleteTables",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        var deleteLinks=(TextBox)typeof(JoinAssist.PreferencesDialog).GetField("deleteLinks",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        deleteTables.Text="128";deleteLinks.Text="512";
        var deleteSettings=(JoinAssist.Preferences)read.Invoke(dialog,null);
        if(deleteSettings.DeleteTableLimit!=128 || deleteSettings.DeleteLinkLimit!=512 || JoinAssist.PreferenceStore.Current.DeleteTableLimit!=64)throw new Exception("DELETE settings are editable drafts, not active until saved");
        foreach(string invalid in new[]{"0","513","bad"})
        {
            deleteTables.Text=invalid;bool invalidLimit=false;try{read.Invoke(dialog,null);}catch(TargetInvocationException ex){invalidLimit=ex.InnerException is ArgumentException;}
            if(!invalidLimit)throw new Exception("Invalid DELETE table limit accepted");
        }
        deleteTables.Text="64";deleteLinks.Text="4097";
        bool invalidLinks=false;try{read.Invoke(dialog,null);}catch(TargetInvocationException ex){invalidLinks=ex.InnerException is ArgumentException;}
        if(!invalidLinks)throw new Exception("Invalid DELETE link limit accepted");deleteLinks.Text="256";
        typeof(JoinAssist.PreferencesDialog).GetMethod("SelectPage",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(dialog,new object[]{"DELETE"});
        NativeMenuTests.Preview(dialog,"delete-settings.png");
        typeof(JoinAssist.PreferencesDialog).GetMethod("SelectPage",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(dialog,new object[]{"Completamento"});
        var execution=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("execution",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        execution.IsChecked=true;
        if(!((JoinAssist.Preferences)read.Invoke(dialog,null)).ExecutionCompletion)throw new Exception("EXEC option binding");
        execution.IsChecked=false;
        if(preferences.TableSelect || preferences.TableSelectTop!=0 || preferences.TableSelectSemicolon)throw new Exception("Table SELECT must default off");
        var tableSelect=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("tableSelect",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        var tableTop=(TextBox)typeof(JoinAssist.PreferencesDialog).GetField("tableSelectTop",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        var tableSemi=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("tableSelectSemicolon",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        if(tableTop.IsEnabled || tableSemi.IsEnabled)throw new Exception("Dependent Table SELECT options disabled initially");
        tableSelect.IsChecked=true;tableTop.Text="100";tableSemi.IsChecked=true;
        var tableSettings=(JoinAssist.Preferences)read.Invoke(dialog,null);
        if(!tableSettings.TableSelect || tableSettings.TableSelectTop!=100 || !tableSettings.TableSelectSemicolon || !tableTop.IsEnabled || !tableSemi.IsEnabled)throw new Exception("Table SELECT UI settings binding");
        tableSelect.IsChecked=false;tableTop.Text="";tableSemi.IsChecked=false;
        var keywords=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("keywords",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        var filters=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("filters",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        keywords.IsChecked=false;filters.IsChecked=false;
        var templatePreferences=(JoinAssist.Preferences)read.Invoke(dialog,null);
        if(templatePreferences.KeywordCompletion || templatePreferences.FilterTemplates)throw new Exception("Typing template controls not read independently");
        var tolerance=(ComboBox)typeof(JoinAssist.PreferencesDialog).GetField("tolerance",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        var remember=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("remember",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        tolerance.SelectedIndex=2;remember.IsChecked=false;
        var searchPreferences=(JoinAssist.Preferences)read.Invoke(dialog,null);
        if(searchPreferences.SearchTolerance!=JoinAssist.SearchTolerance.Tolerant || searchPreferences.RememberChoices)throw new Exception("Search controls not read");
        var insertDefaults=(CheckBox)typeof(JoinAssist.PreferencesDialog).GetField("insertDefaults",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        insertDefaults.IsChecked=false;
        if(((JoinAssist.Preferences)read.Invoke(dialog,null)).InsertIncludeDefaults)throw new Exception("INSERT defaults setting UI binding");
        NativeMenuTests.Preview(dialog,"insert-settings.png");
        var delay=(TextBox)typeof(JoinAssist.PreferencesDialog).GetField("delay",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog);
        delay.Text="0";bool rejected=false;try{read.Invoke(dialog,null);}catch(TargetInvocationException ex){rejected=ex.InnerException is ArgumentException;}
        if(!rejected)throw new Exception("Settings delay validation");
        var store=typeof(JoinAssist.PreferenceStore).GetMethod("Apply",BindingFlags.NonPublic|BindingFlags.Static);
        var original=JoinAssist.PreferenceStore.Current;
        try
        {
            var value=original.Copy();value.Shortcut="Ctrl+Shift+J";value.AcceptEnter=false;store.Invoke(null,new object[]{value});
            var shortcut=assembly.GetType("JoinAssist.AutomaticCompletion").GetMethod("IsShortcut",BindingFlags.NonPublic|BindingFlags.Static);
            var mods=System.Windows.Input.ModifierKeys.Control|System.Windows.Input.ModifierKeys.Shift;
            if(!(bool)shortcut.Invoke(null,new object[]{System.Windows.Input.Key.J,mods}) || (bool)shortcut.Invoke(null,new object[]{System.Windows.Input.Key.J,System.Windows.Input.ModifierKeys.None}))throw new Exception("Configurable shortcut modifiers");
        }
        finally{store.Invoke(null,new object[]{original});dialog.Close();}
        Console.WriteLine("PASS: preferences WPF layout/defaults/validation and configurable shortcut; no user settings written.");
    }
    static void UpdateWindow(Assembly assembly)
    {
        var type=assembly.GetType("JoinAssist.UpdateDialog",true);
        var dialog=(Window)Activator.CreateInstance(type,true);
        try
        {
            var grid=(Grid)dialog.Content;
            var controls=grid.Children.OfType<WrapPanel>().Single().Children.OfType<Button>().ToArray();
            if(!controls.Single(b=>(string)b.Content=="Guida").IsEnabled)throw new Exception("Help must remain available during update checks");
            var buttons=controls.Where(b=>(string)b.Content!="Guida").ToArray();
            if(buttons.Length!=6 || !buttons[0].IsEnabled || buttons[1].IsEnabled || buttons[2].IsEnabled || buttons[4].IsEnabled || buttons[5].IsEnabled)
                throw new Exception("Update window initial button state incorrect");
            if(!grid.Children.OfType<TextBox>().Single().IsReadOnly)throw new Exception("Release notes must be plain read-only text");
            string version=assembly.GetName().Version.ToString(3);
            if(!grid.Children.OfType<TextBlock>().Any(t=>t.Text.Contains(version)))throw new Exception("Installed version missing from update window");
            var releaseType=assembly.GetType("JoinAssist.UpdateRelease",true);
            const string json="{\"draft\":false,\"prerelease\":false,\"tag_name\":\"v99.0.0\",\"html_url\":\"https://github.com/DragonPalowski/JoinAssist/releases/tag/v99.0.0\",\"body\":\"Synthetic notes\",\"assets\":[{\"name\":\"JoinAssist-99.0.0.vsix\",\"state\":\"uploaded\",\"size\":10,\"digest\":\"sha256:0000000000000000000000000000000000000000000000000000000000000000\",\"browser_download_url\":\"https://github.com/DragonPalowski/JoinAssist/releases/download/v99.0.0/JoinAssist-99.0.0.vsix\"}]}";
            var release=releaseType.GetMethod("Parse",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{json});
            type.GetField("release",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(dialog,release);
            var setBusy=type.GetMethod("SetBusy",BindingFlags.NonPublic|BindingFlags.Instance);
            setBusy.Invoke(dialog,new object[]{false});
            if(!buttons[1].IsEnabled || buttons[2].IsEnabled || !buttons[4].IsEnabled || buttons[5].IsEnabled)throw new Exception("New release should enable download/schedule only");
            setBusy.Invoke(dialog,new object[]{true});
            if(buttons.Where((b,i)=>i!=3).Any(b=>b.IsEnabled))throw new Exception("Network operation should disable conflicting actions");
            type.GetField("downloaded",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(dialog,"synthetic.vsix");
            setBusy.Invoke(dialog,new object[]{false});
            if(buttons[1].IsEnabled || !buttons[2].IsEnabled)throw new Exception("Verified download should enable folder button");
            var planType=assembly.GetType("JoinAssist.DeferredPlan",true);var plan=Activator.CreateInstance(planType,true);
            planType.GetProperty("State").SetValue(plan,"Waiting",null);planType.GetProperty("Version").SetValue(plan,"99.0.0",null);
            type.GetField("pending",BindingFlags.NonPublic|BindingFlags.Instance).SetValue(dialog,plan);setBusy.Invoke(dialog,new object[]{false});
            if(!buttons[5].IsEnabled || buttons[4].IsEnabled || buttons[1].IsEnabled)throw new Exception("Waiting update should enable cancellation and prevent duplicates");
            planType.GetProperty("State").SetValue(plan,"Launched",null);setBusy.Invoke(dialog,new object[]{false});
            if(buttons[5].IsEnabled || buttons[4].IsEnabled)throw new Exception("Launched installer cannot be cancelled or scheduled twice");
            using(var stream=assembly.GetManifestResourceStream("JoinAssist.UpdateInstaller.exe"))
            {
                if(stream==null || stream.Length<1024 || stream.ReadByte()!='M' || stream.ReadByte()!='Z')throw new Exception("Standalone worker missing from package resources");
                var bytes=new byte[stream.Length];stream.Position=0;int read=0;while(read<bytes.Length){int n=stream.Read(bytes,read,bytes.Length-read);if(n==0)throw new EndOfStreamException();read+=n;}
                var worker=Assembly.ReflectionOnlyLoad(bytes);
                if(worker.GetName().Version!=assembly.GetName().Version || worker.GetReferencedAssemblies().Any(a=>a.Name.StartsWith("Microsoft.VisualStudio",StringComparison.Ordinal) || a.Name.StartsWith("Microsoft.SqlServer",StringComparison.Ordinal)))throw new Exception("Worker must match plugin version and run without SSMS dependencies");
            }
            var content=(FrameworkElement)dialog.Content;
            content.Measure(new Size(600,420));content.Arrange(new Rect(0,0,600,420));content.UpdateLayout();
            if(content.ActualWidth<=0 || content.ActualHeight<=0)throw new Exception("Update window layout failed");
            planType.GetProperty("State").SetValue(plan,"Waiting",null);setBusy.Invoke(dialog,new object[]{false});
            ((TextBlock)type.GetField("pendingStatus",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dialog)).Text="JoinAssist 99.0.0 pronto: l'installer Microsoft si aprirà quando avrai chiuso tutte le finestre di SSMS. Puoi continuare a lavorare. Attesa massima: 24 ore.";
            NativeMenuTests.Preview(dialog,"deferred-update.png");
            Console.WriteLine("PASS: WPF update window constructs, displays installed version, lays out, and handles available/busy/downloaded button states. No network or installer.");
        }
        finally { dialog.Close(); }
    }
}
