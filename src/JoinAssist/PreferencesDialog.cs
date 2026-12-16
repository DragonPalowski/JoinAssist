using System;
using System.Windows;
using System.Windows.Controls;

namespace JoinAssist
{
    public sealed class PreferencesDialog : Window
    {
        readonly CheckBox automatic,enter,schema,quotes,aliases,uppercase,followStyle,paths,insertDefaults,remember,keywords,filters;
        readonly TextBox delay,cache;
        readonly ComboBox shortcut,tolerance;
        readonly TextBlock error;
        readonly RulesEditor rules;
        readonly CheckBox quickActions;
        readonly CheckBox tableSelect,tableSelectSemicolon;
        readonly CheckBox execution;
        readonly CheckBox executionSafety;
        readonly TextBox tableSelectTop;
        readonly TextBox deleteTables,deleteLinks;
        readonly CheckBox temporaryJoins;
        readonly CheckBox columnJoins;
        readonly CheckBox highlightOccurrences,highlightPairs;
        readonly TabControl tabs;
        public PreferencesDialog():this(null){}
        internal PreferencesDialog(Func<SsmsConnection> connection)
        {
            Title="JoinAssist — Impostazioni";Width=560;Height=485;MinWidth=490;MinHeight=420;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;UiTheme.Dialog(this);
            var root=new DockPanel{Margin=new Thickness(20)};Content=root;
            var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            error=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=System.Windows.Media.Brushes.Firebrick,Margin=new Thickness(0,8,0,8)};footer.Children.Add(error);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};footer.Children.Add(buttons);
            var cancel=new Button{Content="Annulla",IsCancel=true,Padding=new Thickness(18,6,18,6),Margin=new Thickness(0,0,8,0)};buttons.Children.Add(cancel);cancel.Click+=(s,e)=>Close();
            var save=new Button{Content="Salva",IsDefault=true,Padding=new Thickness(18,6,18,6)};buttons.Children.Add(save);save.Click+=Save;
            tabs=new TabControl();root.Children.Add(tabs);
            HelpGuide.Attach(this,buttons,()=>new[]{"cache","format","cache","completion","rules","delete","highlight"}[Math.Max(0,tabs.SelectedIndex)]);
            var body=Tab(tabs,"Completamento");
            var format=Tab(tabs,"Formato SQL");
            var metadata=Tab(tabs,"Cache");
            var search=Tab(tabs,"Ricerca");
            var personal=Tab(tabs,"Regole");
            var deletion=Tab(tabs,"DELETE");
            var highlight=Tab(tabs,"Evidenziazione");
            var value=PreferenceStore.Current;
            deletion.Children.Add(new TextBlock{Text="Limiti per preparare DELETE con dipendenze",TextWrapping=TextWrapping.Wrap});
            deleteTables=Number(deletion,"Numero massimo di tabelle (1–512, inclusa quella iniziale)",value.DeleteTableLimit);
            deleteLinks=Number(deletion,"Numero massimo di collegamenti FK (1–4096)",value.DeleteLinkLimit);
            deletion.Children.Add(new TextBlock{Text="Valori iniziali: 64 tabelle e 256 collegamenti. Se un limite viene superato puoi comunque consultare tabelle, percorsi e motivo del blocco. Aumenta i limiti e riapri il comando per ricalcolare il piano. Non vengono saltate dipendenze e non viene inserito uno script parziale.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,0)});
            deletion.Children.Add(new TextBlock{Text="Il conteggio riguarda le relazioni dello schema, non le righe che soddisfano il WHERE. Non legge né conta i dati. Restano attivi i controlli su cicli, trigger, chiavi e altre forme non supportate; lo script di prova termina con ROLLBACK.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,0)});
            rules=new RulesEditor(value.Rules,connection);personal.Children.Add(rules);
            highlightOccurrences=Check(highlight,"Evidenzia le altre occorrenze del nome sotto il cursore (anche senza selezione)",value.HighlightOccurrences);
            highlight.Children.Add(new TextBlock{Text="Su un alias evidenzia la sua definizione nel FROM e i soli usi nella stessa query; una sottoquery con lo stesso alias resta esclusa. Le variabili valgono fino al GO. Stringhe, commenti e parole chiave non vengono evidenziati.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            highlightPairs=Check(highlight,"Evidenzia la coppia corrispondente: parentesi, BEGIN/END, BEGIN TRY/CATCH, CASE/END e transazioni",value.HighlightPairs);
            highlight.Children.Add(new TextBlock{Text="Metti il cursore accanto a una parentesi o su una parola chiave. BEGIN TRAN mostra COMMIT/ROLLBACK che la chiudono, anche con transazioni annidate, IF/ELSE e CATCH. In rosso un elemento senza corrispondenza. È un'analisi del testo: non segue SQL dinamico o procedure richiamate.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            highlight.Children.Add(new TextBlock{Text="Colori: Strumenti → Opzioni → Ambiente → Tipi di carattere e colori, voci «JoinAssist - …». Primo piano è il bordo, sfondo il riempimento.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});
            automatic=Check(body,"Apri le proposte mentre scrivo",value.Automatic);
            enter=Check(body,"Accetta anche con Invio (Tab è sempre attivo)",value.AcceptEnter);
            keywords=Check(body,"Completa le parole chiave SQL con Tab (SELECT, FROM, WHERE…)",value.KeywordCompletion);
            filters=Check(body,"Prepara LIKE / NOT LIKE e IN / NOT IN con Tab, in base al tipo",value.FilterTemplates);
            execution=Check(body,"Suggerisci procedure e parametri dopo EXEC / EXECUTE",value.ExecutionCompletion);
            executionSafety=Check(body,"Avvisa prima di eseguire UPDATE / DELETE senza WHERE",value.ExecutionSafety);
            body.Children.Add(new TextBlock{Text="Controlla la selezione o tutta la scheda al comando Esegui. Richiede conferma per istruzioni senza WHERE o sintassi non analizzabile. Non analizza il corpo delle procedure richiamate o SQL dinamico; un WHERE presente non garantisce un filtro selettivo.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            body.Children.Add(new TextBlock{Text="Scegli una procedura per preparare la chiamata con parametri nominati. Tab passa tra i valori NULL da compilare; Esc termina. OUTPUT e parametri tabellari ricevono variabili dichiarate. Nessuna procedura viene eseguita.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            quickActions=Check(body,"Abilita Ctrl+Alt+P per Azioni rapide (facoltativo)",value.QuickActionsShortcut);
            tableSelect=Check(body,"Da tabella a SELECT: scrivi una tabella e conferma con Tab",value.TableSelect);
            tableSelectTop=Number(body,"TOP per Da tabella a SELECT (vuoto o 0 = nessun limite)",value.TableSelectTop);
            if(value.TableSelectTop==0)tableSelectTop.Text="";
            tableSelectSemicolon=Check(body,"Aggiungi il punto e virgola alla SELECT preparata",value.TableSelectSemicolon);
            tableSelectTop.IsEnabled=tableSelectSemicolon.IsEnabled=value.TableSelect;
            tableSelect.Checked+=(s,e)=>{tableSelectTop.IsEnabled=tableSelectSemicolon.IsEnabled=true;};
            tableSelect.Unchecked+=(s,e)=>{tableSelectTop.IsEnabled=tableSelectSemicolon.IsEnabled=false;};
            body.Children.Add(new TextBlock{Text="Inizia una nuova istruzione su una riga con almeno un carattere del nome, scegli la tabella/vista e premi Tab. Dopo altre query usa ; o GO. Spazio e Invio non trasformano il testo. Nessuna query viene eseguita.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            body.Children.Add(new TextBlock{Text="LIKE su testo: '%%'. IN su testo: ('', ''); su altri tipi noti: ( ,). Il cursore va nel primo valore. I valori già presenti restano invariati.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            delay=Number(body,"Attesa prima delle proposte (70–2000 ms)",value.DelayMilliseconds);
            cache=Number(metadata,"Durata cache metadati (1–15 minuti)",value.CacheMinutes);
            body.Children.Add(new TextBlock{Text="Scorciatoia per richiamare le proposte",Margin=new Thickness(0,10,0,4)});
            shortcut=new ComboBox{ItemsSource=new[]{"Ctrl+Alt+Space","Ctrl+Shift+J","Ctrl+Alt+J"},SelectedItem=value.Shortcut,MinHeight=28};body.Children.Add(shortcut);
            metadata.Children.Add(new TextBlock{Text="I metadati restano in memoria, separati per connessione e database. Dopo una modifica allo schema usa JoinAssist → Aggiorna metadati.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,0)});
            paths=Check(body,"Proponi percorsi con 2 JOIN e collegamenti tramite FK comuni",value.JoinPaths);
            body.Children.Add(new TextBlock{Text="I collegamenti tramite FK comuni inseriscono un solo JOIN tra le colonne che puntano alla stessa chiave. Sono proposte ricavate, non FK dirette, e possono dare risultati diversi dal percorso con due JOIN.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            temporaryJoins=Check(body,"Proponi ON per tabelle temporanee (collegamenti ricavati, da verificare)",value.TemporaryJoins);
            body.Children.Add(new TextBlock{Text="Usa origine delle colonne e chiavi complete quando risolvibili, poi nomi uguali e tipi compatibili. Ogni ON è una proposta da controllare: non è una FK sulla temporanea e può moltiplicare le righe. Funziona anche con CREATE TABLE e tra due temporanee definite nello script.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            columnJoins=Check(body,"Proponi ON da colonne uguali se manca la foreign key (da verificare)",value.ColumnJoins);
            body.Children.Add(new TextBlock{Text="Per le tabelle non collegate da una FK confronta i nomi delle colonne: prima le chiavi primarie complete, poi colonne chiave o indicizzate con tipi compatibili. È un'ipotesi basata sui nomi: controlla sempre la condizione, può essere sbagliata o moltiplicare le righe. Le FK reali restano prima.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            insertDefaults=Check(body,"Includi colonne con valore predefinito nella struttura INSERT",value.InsertIncludeDefaults);
            search.Children.Add(new TextBlock{Text="Tolleranza nella ricerca di tabelle e colonne",Margin=new Thickness(0,0,0,6)});
            tolerance=new ComboBox{ItemsSource=new[]{"Precisa","Equilibrata","Tollerante"},SelectedIndex=(int)value.SearchTolerance,MinHeight=28};search.Children.Add(tolerance);
            search.Children.Add(new TextBlock{Text="Precisa: nomi, frammenti e inizi di parola. Equilibrata: anche abbreviazioni e piccoli errori da 4 lettere, se manca un nome/prefisso diretto. Tollerante: correzioni anche con risultati diretti e da 3 lettere. Fino a due errori nei nomi più lunghi. Nomi esatti e prefissi corretti restano davanti alle correzioni.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)});
            remember=Check(search,"Ricorda le proposte che scelgo, per server e database",value.RememberChoices);
            search.Children.Add(new TextBlock{Text="La memoria resta su questo PC. Salva soltanto identificativi hash, conteggi e date delle scelte accettate; nessun testo SQL o credenziale. Disattivandola non influenza più le proposte. Azzera elimina subito tutte le scelte, anche se poi chiudi senza salvare.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,12)});
            var reset=new Button{Content="Azzera memoria delle scelte",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,6,12,6)};search.Children.Add(reset);
            reset.Click+=(s,e)=>{try{CompletionHistory.Current.Clear();error.Text="Memoria delle scelte azzerata.";}catch(Exception ex) when(ex is System.IO.IOException || ex is UnauthorizedAccessException){error.Text="Impossibile azzerare la memoria. Verifica i permessi della cartella utente.";}};
            schema=Check(format,"Inserisci sempre lo schema delle nuove tabelle",value.AlwaysSchema);
            quotes=Check(format,"Usa sempre le parentesi quadre nei nuovi nomi",value.QuoteNames);
            aliases=Check(format,"Assegna alias alle nuove tabelle dei JOIN",value.AutomaticAliases);
            uppercase=Check(format,"Scrivi le parole chiave generate in MAIUSCOLO",value.UppercaseKeywords);
            followStyle=Check(format,"Nei JOIN segui lo stile della query (maiuscole, parentesi quadre, schema)",value.FollowQueryStyle);
            format.Children.Add(new TextBlock{Text="Con questa opzione maiuscole/minuscole seguono il JOIN che hai scritto o le parole chiave della query, e parentesi e schema seguono le tabelle già presenti. Le tre opzioni sopra valgono quando la query non dà indicazioni o le mescola.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)});
            format.Children.Add(new TextBlock{Text="Le scelte valgono per tutte le schede e vengono salvate per il prossimo avvio. Schema, parentesi e alias necessari per evitare ambiguità vengono comunque mantenuti. Le query esistenti non vengono riformattate.",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)});
        }
        static StackPanel Tab(TabControl tabs,string title)
        {
            var panel=new StackPanel{Margin=new Thickness(14)};
            tabs.Items.Add(new TabItem{Header=title,Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});return panel;
        }
        internal void SelectPage(string title)
        {
            foreach(TabItem tab in tabs.Items)if((string)tab.Header==title){tabs.SelectedItem=tab;break;}
        }
        static CheckBox Check(Panel body,string label,bool value) { var item=new CheckBox{Content=new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap},IsChecked=value,Margin=new Thickness(0,7,0,7)};body.Children.Add(item);return item; }
        static TextBox Number(Panel body,string label,int value) { body.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,8,0,4)});var item=new TextBox{Text=value.ToString(System.Globalization.CultureInfo.InvariantCulture),MinHeight=26};body.Children.Add(item);return item; }
        internal Preferences Read()
        {
            int milliseconds,minutes;
            if(!int.TryParse(delay.Text,out milliseconds)||!int.TryParse(cache.Text,out minutes))throw new ArgumentException("Inserisci numeri interi per attesa e durata cache.");
            var value=new Preferences{Automatic=automatic.IsChecked==true,AcceptEnter=enter.IsChecked==true,DelayMilliseconds=milliseconds,CacheMinutes=minutes,Shortcut=shortcut.SelectedItem as string,
                AlwaysSchema=schema.IsChecked==true,QuoteNames=quotes.IsChecked==true,AutomaticAliases=aliases.IsChecked==true,UppercaseKeywords=uppercase.IsChecked==true,FollowQueryStyle=followStyle.IsChecked==true,JoinPaths=paths.IsChecked==true,InsertIncludeDefaults=insertDefaults.IsChecked==true};
            value.SearchTolerance=(SearchTolerance)tolerance.SelectedIndex;value.RememberChoices=remember.IsChecked==true;
            value.KeywordCompletion=keywords.IsChecked==true;value.FilterTemplates=filters.IsChecked==true;
            value.ExecutionCompletion=execution.IsChecked==true;
            value.ExecutionSafety=executionSafety.IsChecked==true;
            value.TemporaryJoins=temporaryJoins.IsChecked==true;
            value.ColumnJoins=columnJoins.IsChecked==true;
            value.HighlightOccurrences=highlightOccurrences.IsChecked==true;value.HighlightPairs=highlightPairs.IsChecked==true;
            int tableLimit,linkLimit;
            if(!int.TryParse(deleteTables.Text,out tableLimit) || !int.TryParse(deleteLinks.Text,out linkLimit))throw new ArgumentException("Inserisci numeri interi per i limiti DELETE.");
            value.DeleteTableLimit=tableLimit;value.DeleteLinkLimit=linkLimit;
            value.Rules=rules.Read();
            value.QuickActionsShortcut=quickActions.IsChecked==true;
            int selectTop=0;
            if(!string.IsNullOrWhiteSpace(tableSelectTop.Text) && !int.TryParse(tableSelectTop.Text,out selectTop))throw new ArgumentException("Inserisci un numero intero per TOP oppure lascia vuoto.");
            value.TableSelect=tableSelect.IsChecked==true;value.TableSelectTop=selectTop;value.TableSelectSemicolon=tableSelectSemicolon.IsChecked==true;
            value.Validate();return value;
        }
        void Save(object sender,RoutedEventArgs e)
        {
            try{PreferenceStore.Save(Read());Close();}
            catch(ArgumentException ex){error.Text=ex.Message;}
            catch(Exception ex) when(ex is System.IO.IOException || ex is UnauthorizedAccessException){error.Text="[JA-SETTINGS-02] Impossibile salvare le preferenze. Verifica i permessi della cartella utente.";}
        }
    }
}
