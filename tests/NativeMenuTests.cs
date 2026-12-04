using System;
using System.Collections;
using System.ComponentModel.Composition;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JoinAssist;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;

static class NativeMenuTests
{
    static int checks;
    static void Check(bool value,string label){checks++;if(!value)throw new Exception("Compact menu: "+label);}
    internal static void Run(Assembly plugin)
    {
        var manager=new ResourceManager("JoinAssist.Resources",plugin);
        object resource=manager.GetObject("Menus.ctmenu",System.Globalization.CultureInfo.InvariantCulture);
        Check(resource is byte[] && ((byte[])resource).Length>100 || resource is Stream && ((Stream)resource).Length>100,"Microsoft menu table stored in managed resources");manager.ReleaseAllResources();
        string pkgdef=File.ReadAllText(Path.ChangeExtension(plugin.Location,"pkgdef"));
        Check(pkgdef.Contains("Menus.ctmenu") && pkgdef.Contains(JoinAssistPackage.PackageId) && pkgdef.Contains("AllowsBackgroundLoad"),"registration generated from actual package attributes");
        Check(plugin.GetType("JoinAssist.JoinMarginProvider")==null,"old editor margin provider removed");
        var provider=typeof(JoinEditorProvider).GetCustomAttributes(typeof(ExportAttribute),false).Cast<ExportAttribute>().Single();
        Check(provider.ContractType==typeof(IWpfTextViewCreationListener),"completion attaches without a visible margin");
        using(var container=new ServiceContainer())using(var service=new OleMenuCommandService(container))
        {
            bool invoked=false;
            var method=typeof(JoinAssistPackage).GetMethod("Add",BindingFlags.Static|BindingFlags.NonPublic);
            method.Invoke(null,new object[]{service,0x0400,new Action(()=>invoked=true),null});
            var command=service.FindCommand(new CommandID(new Guid("a2cba72d-020e-4a42-9000-c21be31bf419"),0x0400));
            Check(command!=null,"native command registered");command.Invoke();Check(invoked,"native command reaches callback");
        }
        var template=(DataTemplate)plugin.GetType("JoinAssist.ProposalPresentation").GetMethod("CompactTemplate",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,null);
        template.Seal();
        var panel=(StackPanel)template.LoadContent();var title=(TextBlock)panel.Children[0];var detail=(TextBlock)panel.Children[1];
        panel.DataContext=new JoinProposal{Target="Customers",Source="Orders",ForeignKeyName="FK_Orders_Customers",Predicate="Orders.CustomerId = Customers.Id"};
        title.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();detail.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();
        var frame=new System.Windows.Threading.DispatcherFrame();panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));System.Windows.Threading.Dispatcher.PushFrame(frame);
        Check(RunText(title)=="Customers" && RunText(detail).Contains("FK_Orders_Customers") && !RunText(detail).Contains("Orders.CustomerId"),"compact row keeps FK identity; predicate remains in selected preview");
        panel.DataContext=new JoinProposal{Target="CustomersRev",SharedKeyParent="crm.Customers",Predicate="Orders.CustomerId = CustomersRev.BuyerId",ForeignKeyName="FK_Orders_Customers + FK_Rev_Customers",DisplayText="CustomersRev | 1 JOIN · FK comuni\nFK_Orders_Customers + FK_Rev_Customers"};
        detail.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();panel.GetBindingExpression(FrameworkElement.ToolTipProperty).UpdateTarget();
        Check(RunText(detail).StartsWith("1 JOIN · FK comuni verso crm.Customers",StringComparison.Ordinal) && ((string)panel.ToolTip).Contains("FK_Rev_Customers"),"inferred row is labelled and full supporting constraints are available on hover");
        panel.DataContext=new JoinProposal{IsFilterTemplate=true,TemplateOperator="LIKE",CompletionText="LIKE '%%'",SearchName="LIKE",Category="Filtro SQL",DisplayText="LIKE '%%'  |  Name · varchar(50) · Tab prepara il filtro"};
        title.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();detail.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();
        Check(RunText(title)=="LIKE '%%'" && RunText(detail).Contains("varchar(50)"),"filter row shows the full pattern with known type before acceptance");
        var tempProposal=new JoinProposal{Target="#Subset",TargetTable="#Subset",Predicate="Orders.Id = #Subset.Id",TemporaryJoinBasis="nomi e tipi compatibili"};
        panel.DataContext=tempProposal;title.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();detail.GetBindingExpression(ProposalText.DisplayProperty).UpdateTarget();
        Check(RunText(title)=="#Subset" && RunText(detail).Contains("da verificare") && RunText(detail).Contains("ON Orders.Id = #Subset.Id") && !RunText(detail).StartsWith("FK",StringComparison.Ordinal),"temporary inferred row shows actual equality and review label, never masquerades as a real FK");
        var theme=plugin.GetType("JoinAssist.UiTheme").GetMethod("Dialog",BindingFlags.NonPublic|BindingFlags.Static);
        var window=new Window();var dark=new SolidColorBrush(Color.FromRgb(30,30,30));window.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=dark;
        theme.Invoke(null,new object[]{window});Check(ReferenceEquals(window.Background,dark),"window uses host theme");
        var light=new SolidColorBrush(Colors.White);window.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=light;
        Check(ReferenceEquals(window.Background,light),"theme changes update an open window");window.Close();
        var settings=new PreferencesDialog();
        var tabs=((DockPanel)settings.Content).Children.OfType<TabControl>().Single();
        Check(tabs.Items.Count==7 && tabs.Items.Cast<TabItem>().Select(t=>t.Header as string).SequenceEqual(new[]{"Completamento","Formato SQL","Cache","Ricerca","Regole","DELETE","Evidenziazione"}),"settings include independent DELETE limits and highlight pages");
        tabs.SelectedIndex=3;Preview(settings,"search-settings.png");settings.Close();
        ThemeWindows(plugin);
        RulesWindows(plugin);
        var highlighted=new ProposalText{Display="patients_tb",Match=NameMatching.Match("patients_tb","patietns",SearchTolerance.Balanced)};
        Check(RunText(highlighted)=="patients_tb" && highlighted.Inlines.OfType<System.Windows.Documents.Run>().Any(r=>r.FontWeight==FontWeights.Bold && r.TextDecorations.Count>0),"actual name retained with theme-independent matching highlights");
        var correction=new JoinProposal{CompletionText="patients_tb",SearchName="patients_tb",Match=highlighted.Match};
        Check(correction.PopupDetail.Contains("possibile correzione"),"typo proposal labelled without changing insertion");
        highlighted.Display="p";Check(RunText(highlighted)=="p" && highlighted.Inlines.OfType<System.Windows.Documents.Run>().All(r=>r.TextDecorations==null || r.TextDecorations.Count==0),"alias title does not highlight unrelated characters");
        var samples=new[]{new JoinProposal{CompletionText="patients_tb",SearchName="patients_tb",Category="Tabella",DisplayText="patients_tb  |  Tabella · dbo",Match=NameMatching.Match("patients_tb","patietns",SearchTolerance.Balanced)},
            new JoinProposal{CompletionText="p",SearchName="p",Category="Riferimento",DisplayText="p  |  dbo.prescriptions_tb · tabella/alias della query",Match=NameMatching.Match("prescriptions_tb","presc",SearchTolerance.Balanced)},
            new JoinProposal{CompletionText="o.Id",SearchName="Id",Category="Colonna",DisplayText="Id  |  o (dbo.Orders) · int · PK",Match=NameMatching.Match("Id","Id",SearchTolerance.Balanced)},
            new JoinProposal{CompletionText="i.Id",SearchName="Id",Category="Colonna",DisplayText="Id  |  i (dbo.Items) · int · PK",Match=NameMatching.Match("Id","Id",SearchTolerance.Balanced)}};
        var example=new Window{Width=620,Height=350,Content=new ListBox{ItemsSource=samples,ItemTemplate=template}};
        plugin.GetType("JoinAssist.UiTheme").GetMethod("Dialog",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{example});
        Preview(example,"smart-suggestions.png");example.Close();
        var dialog=(Window)Activator.CreateInstance(plugin.GetType("JoinAssist.DiagnosticDialog"),BindingFlags.NonPublic|BindingFlags.Instance,null,new object[]{new Func<string>(()=>"JoinAssist pronto.")},null);
        dialog.Measure(new Size(dialog.Width,dialog.Height));dialog.Arrange(new Rect(0,0,dialog.Width,dialog.Height));
        Check(((DockPanel)dialog.Content).Children.OfType<TextBox>().Single().Text.Contains("JoinAssist pronto."),"diagnostics available without database access");dialog.Close();
        EditorRouting(plugin);
        Placement(plugin);
        SchemaWindows(plugin);
        Console.WriteLine("PASS: "+checks+" compact-menu checks (native resources, package registration, margin-free editor, command routing, compact rows, theme changes, settings pages, diagnostics).");
    }
    static string RunText(TextBlock block) {return string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text));}
    static object Field(object value,string name){return value.GetType().GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(value);}
    static void RulesWindows(Assembly plugin)
    {
        var saved=PreferenceStore.Current;var apply=typeof(PreferenceStore).GetMethod("Apply",BindingFlags.NonPublic|BindingFlags.Static);
        var rule=new PersonalRule{Name="Ultimi log",Schema="logs",Table="logs_tb",Server="ExampleServer",Database="ExampleDb"};
        try
        {
            apply.Invoke(null,new object[]{new Preferences{Rules=new System.Collections.Generic.List<PersonalRule>{rule}}});
            var settings=new PreferencesDialog();var tabs=((DockPanel)settings.Content).Children.OfType<TabControl>().Single();tabs.SelectedIndex=4;
            object editor=Field(settings,"rules");var drafts=(System.Collections.Generic.List<PersonalRule>)Field(editor,"rules");drafts[0].Name="Draft only";
            var read=(Preferences)typeof(PreferencesDialog).GetMethod("Read",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(settings,null);
            Check(read.Rules[0].Name=="Draft only" && PreferenceStore.Current.Rules[0].Name=="Ultimi log","rules page edits drafts without changing active preferences");
            drafts[0].Name="Ultimi log";
            settings.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=new SolidColorBrush(Color.FromRgb(37,37,38));settings.Resources[EnvironmentColors.ToolWindowTextBrushKey]=Brushes.WhiteSmoke;
            Preview(settings,"personal-rules-dark.png");settings.Close();Check(PreferenceStore.Current.Rules[0].Name=="Ultimi log","closing settings without Save discards draft changes");
            var type=plugin.GetType("JoinAssist.RuleEditDialog");
            foreach(var sample in new[]{rule,new PersonalRule{Kind=PersonalRuleKind.Snippet,Name="Cerca log",Shortcut="ultimilog",Sql="SELECT TOP 100 * FROM logs.logs_tb WHERE message LIKE '%$cursor$%' ORDER BY 1 DESC;"}})
            {
                var dialog=(Window)Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{sample,null,false},null);
                try
                {
                    var draft=(PersonalRule)type.GetMethod("Read",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(dialog,null);
                    Check(draft.Id==sample.Id && draft.Name==sample.Name && !ReferenceEquals(draft,sample),"rule editor keeps stable identity with a separate draft");
                    Check(((TextBox)Field(dialog,"preview")).Text==PersonalRules.Preview(sample),"rule editor displays the actual generated SQL");
                    foreach(string theme in new[]{"dark","light"})
                    {
                        Brush background=theme=="dark"?new SolidColorBrush(Color.FromRgb(37,37,38)):Brushes.White;
                        Brush foreground=theme=="dark"?Brushes.WhiteSmoke:Brushes.Black;
                        dialog.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=background;dialog.Resources[EnvironmentColors.ToolWindowTextBrushKey]=foreground;
                        Layout(dialog);Check(Same(dialog.Background,background) && Same(((TextBox)Field(dialog,"name")).Foreground,foreground),"rule editor and input follow "+theme+" theme");
                        if(sample.Kind==PersonalRuleKind.SelectTable)
                        {
                            var order=(ComboBox)Field(dialog,"order");var column=(ComboBox)Field(dialog,"column");
                            var surface=order.Template.FindName("ComboSurface",order) as Border;
                            Check(surface!=null && Same(surface.Background,background),"fallback combo renders the actual "+theme+" surface");
                            var input=column.Template.FindName("PART_EditableTextBox",column) as TextBox;
                            Check(input!=null && input.Visibility==Visibility.Visible && Same(input.Foreground,foreground) && Same(input.Background,background),"editable column picker retains readable "+theme+" input and surface");
                        }
                        Preview(dialog,"rule-"+sample.Kind+"-"+theme+".png");
                    }
                    ((TextBox)Field(dialog,"name")).Text="Modified";Check(sample.Name!="Modified","editing fields leaves source rule untouched");
                    if(sample.Kind==PersonalRuleKind.SelectTable)
                    {
                        ((ComboBox)Field(dialog,"order")).SelectedIndex=2;((ComboBox)Field(dialog,"column")).Text="message";
                        var configured=(PersonalRule)type.GetMethod("Read",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(dialog,null);
                        Check(configured.Order==RuleOrder.NamedColumn && configured.OrderColumn=="message","dropdown selection and editable named column are read independently");
                        ((TextBox)Field(dialog,"top")).Text="-1";bool rejected=false;
                        try{type.GetMethod("Read",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(dialog,null);}catch(TargetInvocationException ex){rejected=ex.InnerException is ArgumentException;}
                        Check(rejected && ((TextBox)Field(dialog,"preview")).Text=="","invalid table rule is rejected with no misleading preview");
                    }
                }
                finally{dialog.Close();}
            }
        }
        finally{apply.Invoke(null,new object[]{saved});}
    }
    static void ThemeWindows(Assembly plugin)
    {
        var app=Application.Current??new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        object[] keys={typeof(TabControl),typeof(TabItem),typeof(TextBlock),VsResourceKeys.ThemedDialogDefaultStylesKey,
            EnvironmentColors.ToolWindowBackgroundBrushKey,EnvironmentColors.ToolWindowTextBrushKey,EnvironmentColors.ToolWindowBorderBrushKey};
        var saved=keys.ToDictionary(k=>k,k=>app.Resources.Contains(k)?app.Resources[k]:null);
        try
        {
            // Reproduce both routes through Dialog: an inherited light implicit style,
            // and the host's default dictionary being present but not fully themed.
            foreach(bool defaults in new[]{false,true})
            {
                var dictionary=new ResourceDictionary();
                foreach(var type in new[]{typeof(TabControl),typeof(TabItem)})
                {
                    var legacy=new Style(type);legacy.Setters.Add(new Setter(Control.BackgroundProperty,Brushes.White));
                    legacy.Setters.Add(new Setter(Control.ForegroundProperty,Brushes.Black));
                    if(defaults)dictionary[type]=legacy;else app.Resources[type]=legacy;
                }
                var oldText=new Style(typeof(TextBlock));oldText.Setters.Add(new Setter(TextBlock.ForegroundProperty,Brushes.Black));app.Resources[typeof(TextBlock)]=oldText;
                if(defaults){app.Resources.Remove(typeof(TabControl));app.Resources.Remove(typeof(TabItem));app.Resources[VsResourceKeys.ThemedDialogDefaultStylesKey]=dictionary;}
                else app.Resources.Remove(VsResourceKeys.ThemedDialogDefaultStylesKey);
                app.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=Brushes.Black;
                app.Resources[EnvironmentColors.ToolWindowTextBrushKey]=Brushes.White;
                app.Resources[EnvironmentColors.ToolWindowBorderBrushKey]=Brushes.Gray;
                var window=new PreferencesDialog();
                try
                {
                    var tabs=((DockPanel)window.Content).Children.OfType<TabControl>().Single();
                    // Change resources on the same window: no reconstruction/reopening.
                    foreach(string name in new[]{"dark","light","contrast"})
                    {
                        Brush background=name=="light"?Brushes.White:name=="dark"?new SolidColorBrush(Color.FromRgb(37,37,38)):Brushes.Black;
                        Brush foreground=name=="light"?Brushes.Black:name=="dark"?Brushes.WhiteSmoke:Brushes.Yellow;
                        app.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=background;
                        app.Resources[EnvironmentColors.ToolWindowTextBrushKey]=foreground;
                        foreach(TabItem tab in tabs.Items)
                        {
                            tabs.SelectedItem=tab;
                            Layout(window);
                            Check(Same(window.Background,background) && Same(tabs.Background,background) && Same(tab.Background,background),name+": window, tabs and selected header follow host background");
                            var surface=(Border)tabs.Template.FindName("TabSurface",tabs);
                            var header=(Border)tab.Template.FindName("TabHeaderSurface",tab);
                            var headerText=(TextBlock)tab.Template.FindName("TabHeader",tab);
                            Check(Same(headerText.Foreground,foreground) && Same(tab.Foreground,foreground),name+": actual header text follows host foreground");
                            Check(Same(surface.Background,background) && Same(header.Background,background),name+": rendered template surfaces replace Windows light backgrounds");
                            var panel=(StackPanel)((ScrollViewer)tab.Content).Content;
                            var check=panel.Children.OfType<CheckBox>().FirstOrDefault();
                            if(check!=null)Check(Same(check.Foreground,foreground) && Same(((TextBlock)check.Content).Foreground,foreground),name+": checkbox and wrapped text stay readable");
                            Check(panel.Children.OfType<TextBlock>().All(t=>Same(t.Foreground,foreground)),name+": labels and explanations follow theme despite inherited black text style");
                            Check(panel.Children.OfType<TextBlock>().All(t=>t.FontWeight==FontWeights.Normal),name+": selected tab does not make the entire page bold");
                            Check(Same(header.BorderBrush,SystemColors.HighlightBrush) && header.BorderThickness.Bottom==3,name+": selected tab has visible indicator");
                            if(!defaults)Preview(window,"settings-"+name+"-"+tabs.SelectedIndex+".png");
                        }
                        var number=(TextBox)window.GetType().GetField("delay",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(window);
                        Check(Same(number.Background,background) && Same(number.Foreground,foreground),name+": editable values follow host palette");
                    }
                }
                finally{window.Close();}
            }
            var list=new ListBox();var row=new ListBoxItem{Content=new TextBlock{Text="Selected proposal"},Foreground=Brushes.Lime};list.Items.Add(row);
            var picker=new Window{Width=400,Height=200,Content=list};
            plugin.GetType("JoinAssist.UiTheme").GetMethod("Dialog",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,new object[]{picker});
            Layout(picker);Check(Same(((TextBlock)row.Content).Foreground,Brushes.Lime),"row text inherits selection foreground rather than fixed window foreground");picker.Close();
        }
        finally{foreach(var key in keys){app.Resources.Remove(key);if(saved[key]!=null)app.Resources[key]=saved[key];}}
    }
    static bool Same(Brush a,Brush b){return a is SolidColorBrush && b is SolidColorBrush && ((SolidColorBrush)a).Color==((SolidColorBrush)b).Color;}
    static void Layout(Window window)
    {
        var content=(FrameworkElement)window.Content;content.Measure(new Size(window.Width-40,window.Height-70));
        content.Arrange(new Rect(0,0,window.Width-40,window.Height-70));content.UpdateLayout();
        var frame=new System.Windows.Threading.DispatcherFrame();
        content.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>frame.Continue=false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
    static void Placement(Assembly plugin)
    {
        var type=plugin.GetType("JoinAssist.MenuPlacement");var contract=type.GetNestedType("IStore",BindingFlags.NonPublic);var apply=type.GetMethod("Apply",BindingFlags.Static|BindingFlags.NonPublic);
        bool initialized=false;string value="{00000000-0000-0000-0000-000000000001},2048";int writes=0;
        string existing=value;
        var store=new InterfaceStub(contract,c=>{
            if(c.MethodName=="get_Initialized")return initialized;
            if(c.MethodName=="ReadAllowed")return value;
            if(c.MethodName=="WriteAllowed"){value=(string)c.Args[0];writes++;}
            if(c.MethodName=="MarkInitialized")initialized=true;
            return null;
        });
        apply.Invoke(null,new[]{store.GetTransparentProxy()});
        Check(initialized && writes==1 && value==existing+";{a2cba72d-020e-4a42-9000-c21be31bf419},4096","first-run placement appends only JoinAssist; preserves other menus");
        value=existing;apply.Invoke(null,new[]{store.GetTransparentProxy()});
        Check(writes==1 && value==existing,"later customization is respected; menu not forced back on every start");
        initialized=false;value="A2CBA72D-020E-4A42-9000-C21BE31BF419,4096";apply.Invoke(null,new[]{store.GetTransparentProxy()});
        Check(initialized && writes==1,"existing menu entry is not duplicated regardless of GUID formatting");
    }
    static void SchemaWindows(Assembly plugin)
    {
        var columns=new System.Collections.Generic.List<ColumnChoice>{new ColumnChoice{Selected=true,Sql="o.Id",Description="int · PK"},new ColumnChoice{Selected=true,Sql="o.Name",Description="nvarchar(40)"}};
        var star=(Window)Activator.CreateInstance(plugin.GetType("JoinAssist.StarDialog"),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{columns},null);
        star.Measure(new Size(star.Width,star.Height));star.Arrange(new Rect(0,0,star.Width,star.Height));
        var root=(DockPanel)star.Content;Check(root.Children.OfType<TextBox>().Single().Text=="o.Id, o.Name","star window previews selected columns");
        Preview(star,"star-expansion.png");
        var all=root.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToList();
        all.Single(b=>(string)b.Content=="Nessuna").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(columns.All(c=>!c.Selected) && !all.Single(b=>(string)b.Content=="Inserisci colonne").IsEnabled,"empty star selection disables insertion");
        all.Single(b=>(string)b.Content=="Tutte").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Check(columns.All(c=>c.Selected),"select all restores source order");star.Close();
        var info=(Window)Activator.CreateInstance(plugin.GetType("JoinAssist.ObjectInfoDialog"),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{new System.Collections.Generic.List<ObjectInfo>{new ObjectInfo{Name="o",Columns=columns,Relationships="FK_Orders_Customers"}}},null);
        info.Measure(new Size(info.Width,info.Height));info.Arrange(new Rect(0,0,info.Width,info.Height));
        var tabs=((DockPanel)info.Content).Children.OfType<TabControl>().Single();Check(tabs.Items.Count==2,"schema sheet separates columns and FK relationships");Preview(info,"object-info.png");info.Close();
        var plan=new DeletePlan{Script="-- Synthetic preview only\r\nBEGIN TRANSACTION;\r\nDELETE FROM Orders WHERE Id=@id;\r\nROLLBACK TRANSACTION;"};
        plan.Steps.Add(new DeleteStep{Table=new DeleteTable{Schema="dbo",Name="Items"},Explicit=true,Relationships="FK_Items_Orders"});
        plan.Steps.Add(new DeleteStep{Table=new DeleteTable{Schema="dbo",Name="Orders"},Explicit=true,Relationships="filtro originale"});
        var deletion=(Window)Activator.CreateInstance(plugin.GetType("JoinAssist.DeletePlanDialog"),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{plan},null);
        var deleteRoot=(DockPanel)deletion.Content;var deleteTabs=deleteRoot.Children.OfType<TabControl>().Single();
        Check(deleteTabs.Items.Count==3 && ((TextBox)((TabItem)deleteTabs.Items[1]).Content).IsReadOnly,"DELETE script is read-only alongside a separate exploration tab");
        var deleteButtons=deleteRoot.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToList();
        Check(deleteButtons.Single(b=>(string)b.Content=="Inserisci script di prova").IsEnabled && deleteButtons.Single(b=>(string)b.Content=="Annulla").IsCancel,"DELETE preview explicitly inserts or cancels; no execution action");
        Preview(deletion,"delete-plan.png");deletion.Close();
        var blocked=new DeletePlan();blocked.Problems.Add("Ciclo: Orders → Items → Orders. Piano non generato.");
        deletion=(Window)Activator.CreateInstance(plugin.GetType("JoinAssist.DeletePlanDialog"),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{blocked},null);
        deleteRoot=(DockPanel)deletion.Content;
        Check(!deleteRoot.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b=>(string)b.Content=="Inserisci script di prova").IsEnabled,"blocked DELETE cannot be inserted");
        Preview(deletion,"delete-plan-blocked.png");deletion.Close();
        var graph=new DeleteSchema();var staff=new DeleteTable{Id=1,Schema="dbo",Name="Staff",BareAllowed=true};staff.Columns.Add("Id");staff.PrimaryKey.Add("Id");graph.Tables.Add(staff);
        for(int i=2;i<=70;i++)
        {
            var table=new DeleteTable{Id=i,Schema="dbo",Name="StaffRef"+i};table.Columns.AddRange(new[]{"Id","StaffId"});table.PrimaryKey.Add("Id");graph.Tables.Add(table);
            var key=new ForeignKey{Id=i,Name="FK_Staff_"+i,ChildId=i,ParentId=1};key.Columns.Add(new KeyColumn{Ordinal=1,Child="StaffId",Parent="Id"});graph.Links.Add(new DeleteLink{Key=key});
        }
        string query="DELETE FROM Staff WHERE Id=1;";blocked=DeletePlanner.Build(DeleteRequest.Create(query,query.Length),graph);
        deletion=(Window)Activator.CreateInstance(plugin.GetType("JoinAssist.DeletePlanDialog"),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{blocked},null);
        deleteRoot=(DockPanel)deletion.Content;deleteTabs=deleteRoot.Children.OfType<TabControl>().Single();
        Check(deleteTabs.SelectedIndex==2 && !deleteRoot.Children.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b=>(string)b.Content=="Inserisci script di prova").IsEnabled,"oversized blocked plan opens exploration but cannot insert");
        Check(deleteRoot.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("70 tabelle")) && deleteRoot.Children.OfType<TextBox>().Single().Text.Contains("64"),"counts and blocking reason remain visible on every tab");
        var exploration=(DockPanel)((TabItem)deleteTabs.Items[2]).Content;var grid=exploration.Children.OfType<Grid>().Single();
        var found=grid.Children.OfType<ListBox>().Single();var path=grid.Children.OfType<TextBox>().Single();var filter=exploration.Children.OfType<TextBox>().Single();
        Check(found.Items.Count==70 && path.IsReadOnly,"all discovered tables are browsable, details read-only");
        found.SelectedIndex=1;Check(path.Text.Contains("[dbo].[Staff]") && path.Text.Contains("[dbo].[StaffRef2]") && path.Text.Contains("FK_Staff_2") && path.Text.Contains("StaffId"),"selection displays root-to-child path, actual FK and columns");
        filter.Text="StaffRef69";Check(found.Items.Count==1 && path.Text.Contains("FK_Staff_69"),"table filtering updates selected path");
        filter.Text="FK_Staff_70";Check(found.Items.Count==1 && path.Text.Contains("StaffRef70"),"primary-path FK filter works");
        filter.Text="no-such-object";Check(found.Items.Count==0 && path.Text.Contains("Seleziona"),"empty filter does not retain stale table details");filter.Text="";
        foreach(string themeName in new[]{"dark","light"})
        {
            Brush background=themeName=="dark"?new SolidColorBrush(Color.FromRgb(37,37,38)):Brushes.White;Brush foreground=themeName=="dark"?Brushes.WhiteSmoke:Brushes.Black;
            deletion.Resources[EnvironmentColors.ToolWindowBackgroundBrushKey]=background;deletion.Resources[EnvironmentColors.ToolWindowTextBrushKey]=foreground;
            Layout(deletion);Check(Same(path.Foreground,foreground) && Same(path.Background,background) && Same(found.Foreground,foreground),"diagnostic graph follows "+themeName+" theme");
            Preview(deletion,"delete-exploration-"+themeName+".png");
        }
        deletion.Close();
    }
    internal static void Preview(Window window,string name)
    {
        // Test windows are never shown. Always lay them out, so layout/theme checks after a
        // preview behave the same whether or not JOINASSIST_TEST_PREVIEW requests images.
        var content=(FrameworkElement)window.Content;
        content.Measure(new Size(window.Width-40,window.Height-70));content.Arrange(new Rect(0,0,window.Width-40,window.Height-70));content.UpdateLayout();
        string folder=Environment.GetEnvironmentVariable("JOINASSIST_TEST_PREVIEW");if(string.IsNullOrEmpty(folder))return;
        Directory.CreateDirectory(folder);
        var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)window.Width-40,(int)window.Height-70,96,96,PixelFormats.Pbgra32);
        var background=new DrawingVisual();using(var drawing=background.RenderOpen())drawing.DrawRectangle(window.Background,null,new Rect(0,0,image.PixelWidth,image.PixelHeight));image.Render(background);image.Render(content);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));using(var file=File.Create(Path.Combine(folder,name)))png.Save(file);
    }
    static void EditorRouting(Assembly plugin)
    {
        var properties=new Microsoft.VisualStudio.Utilities.PropertyCollection();bool closed=false;
        var grid=new Grid();var buffer=new InterfaceStub(typeof(Microsoft.VisualStudio.Text.ITextBuffer),null);var caret=new InterfaceStub(typeof(ITextCaret),null);
        var view=new InterfaceStub(typeof(IWpfTextView),c=>c.MethodName=="get_VisualElement"?(object)grid:c.MethodName=="get_Properties"?properties:c.MethodName=="get_IsClosed"?closed:c.MethodName=="get_TextBuffer"?buffer.GetTransparentProxy():c.MethodName=="get_Caret"?caret.GetTransparentProxy():null);
        var type=plugin.GetType("JoinAssist.JoinEditorController");
        var resolve=type.GetMethod("FromView",BindingFlags.Static|BindingFlags.NonPublic);
        object[] argument={view.GetTransparentProxy()};
        Check(resolve.Invoke(null,argument)==null,"non-SQL active view never falls back to an earlier SQL tab");
        var controller=Activator.CreateInstance(type,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{view.GetTransparentProxy(),null,null},null);
        properties.AddProperty(type,controller);
        Check(ReferenceEquals(resolve.Invoke(null,argument),controller),"menu resolves controller belonging to this view");
        closed=true;Check(resolve.Invoke(null,argument)==null,"closed query tab cannot receive commands");closed=false;
        ((IDisposable)controller).Dispose();Check(!properties.ContainsProperty(type) && resolve.Invoke(null,argument)==null,"closed controller unregisters itself");
        Check(view.Events.All(e=>e.Value==0) && buffer.Events.All(e=>e.Value==0) && caret.Events.All(e=>e.Value==0),"margin-free editor releases all handlers");
    }
}
