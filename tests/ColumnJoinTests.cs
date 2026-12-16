using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using JoinAssist;

static class ColumnJoinTests
{
    static int checks;
    static void Check(bool value,string name){checks++;if(!value)throw new Exception("Shared-column JOIN: "+name);}
    static AutomaticTrigger Trigger(string sample)
    {int at=sample.IndexOf('|');var trigger=AutomaticTrigger.TryCreate(sample.Remove(at,1),at);Check(trigger!=null,"trigger: "+sample);return trigger;}
    static readonly CatalogSnapshot catalog=new CatalogSnapshot();
    // "name type", with * for a primary key member and ! for the leading column of another index.
    static void Table(FakeDatabase db,int id,string name,params string[] columns)
    {
        var table=new CatalogObject{Id=id,Schema="dbo",Name=name,Kind="U",Loaded=true,BareAllowed=true};
        foreach(var text in columns)
        {
            var parts=text.TrimEnd('*','!').Split(' ');bool key=text.EndsWith("*",StringComparison.Ordinal),lead=text.EndsWith("!",StringComparison.Ordinal);
            table.Columns.Add(new ColumnShape{Name=parts[0],TypeName=parts[1],PrimaryKey=key});
            db.SharedColumns.Add(new object[]{id,parts[0],parts[1],key,key||lead});
        }
        catalog.Objects.Add(table);
    }
    static FakeDatabase Schema()
    {
        catalog.Objects.Clear();var db=new FakeDatabase();
        Table(db,1,"patients","patient_no int*","town_code char","doctor_code int!","id int","inserted_on datetime!","remarks varchar");
        Table(db,2,"towns","town_code char*","description varchar","remarks varchar");
        Table(db,3,"companies","id int*","remarks varchar");
        Table(db,4,"visits","visit_no int*","patient_no int","doctor_code int","inserted_on datetime!");
        Table(db,5,"contracts","company_no int*","town_code char*","remarks varchar");
        Table(db,6,"doctor_shifts","shift_no int*","doctor_code int");
        Table(db,7,"mismatch","town_code int*");
        return db;
    }
    static List<JoinProposal> Infer(FakeDatabase db,AutomaticTrigger trigger,params ForeignKey[] keys)
    {
        new ShapeResolver(catalog,CancellationToken.None).ResolveAsync(trigger.Context,true).GetAwaiter().GetResult();
        return ColumnJoins.LoadAsync(db,trigger,catalog,keys,CancellationToken.None,null).GetAwaiter().GetResult();
    }
    internal static void Run()
    {
        var saved=PreferenceStore.Current;
        try{var preferences=saved.Copy();preferences.ColumnJoins=true;PreferenceStore.Apply(preferences);Cases();}
        finally{PreferenceStore.Apply(saved);}
        Console.WriteLine("PASS: "+checks+" shared-column JOIN inference checks (complete keys, generic names, types, real FK precedence, ON, limits, failure and opt-out). Synthetic metadata only.");
    }
    static void Cases()
    {
        using(var db=Schema())
        {
            var trigger=Trigger("SELECT * FROM patients INNER JOIN tow|");var items=Infer(db,trigger);
            var town=items.Single(p=>p.TargetTable=="towns");
            Check(town.Sql("INNER")=="INNER JOIN towns ON patients.town_code = towns.town_code","lookup by the target's complete key");
            Check(town.PopupDetail.StartsWith("Colonne uguali",StringComparison.Ordinal) && town.PopupDetail.Contains("da verificare") && town.PopupDetail.Contains(town.Predicate),"visibly a guess, with its condition");
            Check(items.Single(p=>p.TargetTable=="visits").Predicate=="patients.patient_no = visits.patient_no","the source key finds child tables, without extra partial matches");
            Check(!items.Any(p=>p.TargetTable=="companies"),"a generic Id on both sides is not a relationship");
            Check(!items.Any(p=>p.TargetTable=="mismatch"),"incompatible types are excluded");
            var contract=items.Single(p=>p.TargetTable=="contracts");
            Check(contract.Predicate=="patients.town_code = contracts.town_code" && !contract.ColumnJoinBasis.Contains("completa"),"part of a composite key is never called a complete key");
            Check(items.Single(p=>p.TargetTable=="doctor_shifts").Predicate=="patients.doctor_code = doctor_shifts.doctor_code","an indexed source column is key-like");
            Check(!items.Any(p=>p.Predicate.Contains("inserted_on") || p.Predicate.Contains("remarks")),"indexed dates and plain text columns do not create JOINs");
            Check(items.All(p=>p.TargetTable!="patients"),"no guessed self JOIN");
            var command=db.Commands.Single();
            Check(command.CommandText.TrimStart().StartsWith("SELECT",StringComparison.Ordinal) && !command.CommandText.Contains("town_code"),"one read of metadata, names only as parameters");

            var all=items.Concat(CompletionEngine.TableItems(catalog,trigger,null)).ToList();var ordered=trigger.OrderMatches(all);
            Check(ordered[0]==town && ordered.Any(p=>p.IsName && p.TargetTable=="towns"),"the guess precedes the bare table name, which stays available");

            var key=new ForeignKey{Id=1,Name="FK",ChildId=1,ParentId=2,ChildSchema="dbo",ChildTable="patients",ParentSchema="dbo",ParentTable="towns"};
            key.Columns.Add(new KeyColumn{Ordinal=1,Child="town_code",Parent="town_code"});
            Check(!Infer(db,Trigger("SELECT * FROM patients INNER JOIN tow|"),key).Any(p=>p.TargetTable=="towns"),"a real foreign key replaces the guess for that pair");

            items=Infer(db,Trigger("SELECT * FROM patients p INNER JOIN towns t ON t|"));
            Check(items.Any(p=>p.Predicate=="p.town_code = t.town_code" && p.ContextRank<1000),"ON uses the written aliases");
            Check(items.Any(p=>p.Predicate=="p.remarks = t.remarks" && p.ContextRank>1000),"after ON weak matches stay below column names");
            Check(Infer(db,Trigger("SELECT * FROM patients INNER JOIN #t|")).Count==0,"temporary names keep their own inference");
        }
        using(var db=Schema())
        {
            for(int i=0;i<700;i++)Table(db,1000+i,"a_filler"+i.ToString("000"),"patient_no int");
            var trigger=Trigger("SELECT * FROM patients INNER JOIN tow|");var items=Infer(db,trigger);
            Check(items.Any(p=>p.TargetTable=="towns") && items.Count<=610 && trigger.Context.IndirectCapped,"the limit keeps typed names and asks for a reload when the prefix changes");
        }
        using(var db=new FakeDatabase{RichColumns=true})
        {
            db.SharedColumns.Add(new object[]{2,"OrderId","int",true,true});
            var trigger=Trigger("SELECT * FROM Items INNER JOIN Cust|");var items=trigger.OrderMatches(CompletionEngine.LoadAsync(db,trigger,CancellationToken.None).GetAwaiter().GetResult());
            Check(items.Any(p=>p.ColumnJoinBasis!=null && p.Predicate=="Items.OrderId = Customers.OrderId"),"the completion pipeline adds shared-column proposals");
            db.SharedColumnsFail=true;trigger=Trigger("SELECT * FROM Items INNER JOIN Ord|");
            items=trigger.OrderMatches(CompletionEngine.LoadAsync(db,trigger,CancellationToken.None).GetAwaiter().GetResult());
            Check(items.Any(p=>!p.IsName && p.ForeignKeyName=="FK_Items_Orders"),"a failed optional read keeps the real foreign keys");
        }
        using(var db=Schema())
        {
            var trigger=Trigger("SELECT * FROM patients INNER JOIN tow|");var town=Infer(db,trigger).First(p=>p.TargetTable=="towns");int reads=db.Commands.Count;
            var preferences=PreferenceStore.Current;preferences.ColumnJoins=false;PreferenceStore.Apply(preferences);
            Check(!trigger.Matches(town) && Infer(db,trigger).Count==0 && db.Commands.Count==reads,"opt-out hides loaded guesses and reads nothing");
            string file=Path.GetTempFileName();
            try{File.WriteAllText(file,"{}");Check(PreferenceStore.Load(file).ColumnJoins,"older preferences inherit the default");PreferenceStore.Write(file,preferences);Check(!PreferenceStore.Load(file).ColumnJoins,"opt-out persists");}
            finally{File.Delete(file);}
        }
    }
}
