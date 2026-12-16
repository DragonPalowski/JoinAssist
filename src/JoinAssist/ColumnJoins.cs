using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace JoinAssist
{
    // Optional equalities inferred between ordinary tables that share column names, for schemas
    // that do not declare their foreign keys. They are guesses to review: they never become
    // ForeignKey objects, and are not offered for a pair already linked by a real one.
    internal static class ColumnJoins
    {
        const int Limit=600;
        // Alone, these names say nothing about a relationship (Orders.Id = Customers.Id).
        static readonly HashSet<string> generic=new HashSet<string>(new[]{"id","key","pk","code","codice","cod","name","nome","description","descrizione","descr","type","tipo",
            "status","stato","note","notes","guid","rowguid","uid","prog","progr","progressivo","number","numero","num","anno","year","version","versione"},StringComparer.OrdinalIgnoreCase);
        sealed class SharedColumn {internal int ObjectId;internal ColumnShape Shape;internal bool Indexed;}
        sealed class Target {internal string Name,Schema,Sql,Reference,Alias;internal int ObjectId;internal List<ColumnShape> Columns;internal HashSet<string> Indexed;}

        internal static bool Enabled(AutomaticTrigger trigger)
        {return PreferenceStore.Read.ColumnJoins && (trigger.Mode==CompletionMode.Join || trigger.Mode==CompletionMode.Predicate || trigger.Mode==CompletionMode.PartialPredicate);}
        internal static async Task<List<JoinProposal>> LoadAsync(DbConnection connection,AutomaticTrigger trigger,CatalogSnapshot catalog,IEnumerable<ForeignKey> keys,CancellationToken cancel,MetadataScope scope)
        {
            var result=new List<JoinProposal>();if(!Enabled(trigger))return result;
            var context=trigger.Context;
            var sources=context.Tables.Where(t=>!t.IsLocal && !LocalTables.IsLocal(t.Name) && (!context.PredicateOnly || !ReferenceEquals(t,context.LastJoinTarget))).Take(50).ToList();
            if(sources.Count==0)return result;
            if(context.PredicateOnly)
            {
                var use=context.LastJoinTarget;if(use==null || use.IsLocal || LocalTables.IsLocal(use.Name))return result;
                return Build(trigger,sources,new[]{new Target{Name=use.Name,Schema=use.Schema??use.ResolvedSchema,Sql=use.Reference,Reference=use.Reference,Alias=use.Alias,ObjectId=use.ObjectId,
                    Columns=use.Columns,Indexed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)}},keys,new SharedColumn[0],cancel);
            }
            if(trigger.Prefix.Length==1 && LocalTables.IsLocal(trigger.Prefix[0]))return result;
            List<SharedColumn> shared;
            try{shared=await ReadAsync(connection,sources,cancel,scope).ConfigureAwait(false);}
            // An optional extra must not take away the real FK proposals already loaded.
            catch(DbException) when(!cancel.IsCancellationRequested){return result;}
            var columns=shared.ToLookup(c=>c.ObjectId);var used=new HashSet<int>(context.Tables.SelectMany(t=>t.Maps).Select(m=>m.ObjectId));
            string typed=trigger.Prefix.LastOrDefault()??"";
            // Names matching the typed prefix go first, so the limit only drops what is not visible now.
            var targets=catalog.Objects.Where(o=>o.Kind=="U" && !used.Contains(o.Id) && columns.Contains(o.Id))
                .Select(o=>new{Object=o,Wanted=trigger.Matches(new JoinProposal{TargetSchema=o.Schema,TargetTable=o.Name,CompletionText=o.Name})})
                .OrderBy(x=>x.Wanted?0:1).ThenBy(x=>NameMatching.Score(x.Object.Name,typed)).ThenBy(x=>x.Object.Name,StringComparer.OrdinalIgnoreCase)
                .Select(x=>{
                    var o=x.Object;string alias=JoinBuilder.NecessaryAlias(context,o.Name,o.Id);
                    string sql=PreferenceStore.Read.AlwaysSchema || !o.BareAllowed || context.Ctes.ContainsKey(o.Name)?SqlName.Format(o.Schema)+"."+SqlName.Format(o.Name):SqlName.Format(o.Name);
                    return new Target{Name=o.Name,Schema=o.Schema,Sql=sql,Alias=alias,Reference=alias==null?sql:SqlName.Format(alias),ObjectId=o.Id,
                        Columns=columns[o.Id].Select(c=>c.Shape).ToList(),Indexed=new HashSet<string>(columns[o.Id].Where(c=>c.Indexed).Select(c=>c.Shape.Name),StringComparer.OrdinalIgnoreCase)};
                });
            return Build(trigger,sources,targets,keys,shared,cancel);
        }
        static List<JoinProposal> Build(AutomaticTrigger trigger,IList<TableUse> sources,IEnumerable<Target> targets,IEnumerable<ForeignKey> keys,IEnumerable<SharedColumn> shared,CancellationToken cancel)
        {
            var context=trigger.Context;var result=new List<JoinProposal>();var relationships=keys.ToList();
            var indexed=new HashSet<string>(shared.Where(c=>c.Indexed).Select(c=>c.ObjectId+"\0"+c.Shape.Name),StringComparer.OrdinalIgnoreCase);
            foreach(var target in targets)
            {
                cancel.ThrowIfCancellationRequested();
                if(result.Count>=Limit){context.IndirectCapped=true;break;}
                var right=Unique(target.Columns);if(right.Count==0)continue;
                foreach(var source in sources)
                {
                    var ids=new HashSet<int>(source.Maps.Select(m=>m.ObjectId));
                    if(target.ObjectId!=0 && relationships.Any(k=>ids.Contains(k.ChildId) && k.ParentId==target.ObjectId || ids.Contains(k.ParentId) && k.ChildId==target.ObjectId))continue;
                    var left=Unique(source.Columns);if(left.Count==0)continue;
                    Func<IEnumerable<string>,string> equality=names=>string.Join(" "+PreferenceStore.Keyword("AND")+" ",names.Select(n=>source.Reference+"."+SqlName.Format(left[n].Name)+" = "+target.Reference+"."+SqlName.Format(right[n].Name)));
                    Action<IList<string>,string,int> add=(names,basis,rank)=>{
                        string predicate=equality(names);
                        result.Add(new JoinProposal{Target=target.Sql,TargetTable=target.Name,TargetSchema=target.Schema,Alias=target.Alias,Source=source.Reference,Predicate=predicate,
                            ColumnJoinBasis=basis,ForeignKeyName=basis,Warning=" [collegamento ricavato dai nomi, non FK: verificare righe e cardinalità]",ContextRank=rank,
                            SearchIdentity="column-join\0"+target.Schema+"\0"+target.Name+"\0"+predicate});
                    };
                    Func<string,bool> comparable=n=>left.ContainsKey(n) && right.ContainsKey(n) && TemporaryJoins.Compatible(left[n],right[n]);
                    Func<IEnumerable<ColumnShape>,List<string>> completeKey=all=>{
                        var names=(all??new ColumnShape[0]).Where(c=>c.PrimaryKey==true).Select(c=>c.Name).ToList();
                        return names.Count>0 && names.All(comparable) && !names.All(generic.Contains)?names:null;
                    };
                    var proposed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var targetKey=completeKey(target.Columns);var sourceKey=completeKey(source.Columns);
                    if(targetKey!=null){add(targetKey,"chiave completa di "+SqlName.Format(target.Name),22);if(targetKey.Count==1)proposed.Add(targetKey[0]);}
                    if(sourceKey!=null && (targetKey==null || !new HashSet<string>(sourceKey,StringComparer.OrdinalIgnoreCase).SetEquals(targetKey)))
                    {add(sourceKey,"chiave completa di "+SqlName.Format(source.Name),23);if(sourceKey.Count==1)proposed.Add(sourceKey[0]);}
                    Func<string,bool> keyLike=n=>!generic.Contains(n) && KeyType(left[n]) && (left[n].PrimaryKey==true || right[n].PrimaryKey==true || left[n].ForeignKey==true || right[n].ForeignKey==true ||
                        target.Indexed.Contains(n) || left[n].BaseObjectId!=0 && indexed.Contains(left[n].BaseObjectId+"\0"+left[n].BaseColumn));
                    var common=left.Keys.Where(n=>comparable(n) && !proposed.Contains(n)).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase);
                    if(!context.PredicateOnly)
                    {
                        // A complete key already explains the link; partial ones would only add noise to the list.
                        if(proposed.Count==0 && targetKey==null && sourceKey==null)
                            foreach(string name in common.Where(keyLike).Take(3))add(new[]{name},"colonna chiave o indicizzata",28);
                        continue;
                    }
                    if(trigger.Mode==CompletionMode.PartialPredicate && !string.IsNullOrEmpty(trigger.PredicatePrefix))
                        common=common.Where(n=>{string p=equality(new[]{n});return PredicateCompletion.Matches(trigger.PredicatePrefix,p) || PredicateCompletion.Matches(trigger.PredicatePrefix,PredicateCompletion.Reverse(p));}).OrderBy(n=>n,StringComparer.OrdinalIgnoreCase);
                    // After ON the tables are already chosen: every shared column is listed, the weak ones below the column names.
                    foreach(string name in common.OrderBy(n=>keyLike(n)?0:1).Take(32))
                        if(keyLike(name))add(new[]{name},"colonna chiave o indicizzata",28);else add(new[]{name},"stesso nome e tipo compatibile",2000);
                }
            }
            return result;
        }
        static async Task<List<SharedColumn>> ReadAsync(DbConnection connection,IEnumerable<TableUse> sources,CancellationToken cancel,MetadataScope scope)
        {
            var names=sources.SelectMany(s=>s.Columns??new List<ColumnShape>()).Select(c=>c.Name).Where(n=>!string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).Take(1000).ToList();
            if(names.Count==0)return new List<SharedColumn>();
            return await MetadataCache.ReadAsync(scope,"shared-columns:"+string.Join("\0",names),()=>ReadRawAsync(connection,names,cancel),cancel).ConfigureAwait(false);
        }
        static async Task<List<SharedColumn>> ReadRawAsync(DbConnection connection,IList<string> names,CancellationToken cancel)
        {
            if(connection.State!=ConnectionState.Open)await connection.OpenAsync(cancel).ConfigureAwait(false);
            var result=new List<SharedColumn>();
            using(var command=connection.CreateCommand())
            {
                command.CommandTimeout=10;
                for(int i=0;i<names.Count;i++)MetadataReader.Add(command,"@name"+i,names[i]);
                // Primary keys are always read in full, so a partial match is never taken for a complete key.
                command.CommandText=@"SELECT sc.object_id,sc.name,ty.name,
CONVERT(bit,COALESCE(ix.is_key,0)),CONVERT(bit,COALESCE(ix.is_leading,0))
FROM sys.columns AS sc /* ja_shared_columns */
JOIN sys.tables AS tb ON tb.object_id=sc.object_id AND tb.is_ms_shipped=0
JOIN sys.types AS ty ON ty.user_type_id=sc.user_type_id
LEFT JOIN (SELECT ic.object_id,ic.column_id,MAX(CASE WHEN i.is_primary_key=1 THEN 1 ELSE 0 END) AS is_key,MAX(CASE WHEN ic.key_ordinal=1 THEN 1 ELSE 0 END) AS is_leading
    FROM sys.index_columns AS ic JOIN sys.indexes AS i ON i.object_id=ic.object_id AND i.index_id=ic.index_id
    WHERE ic.key_ordinal>0 AND i.is_disabled=0 GROUP BY ic.object_id,ic.column_id) AS ix ON ix.object_id=sc.object_id AND ix.column_id=sc.column_id
WHERE sc.name IN ("+string.Join(",",names.Select((n,i)=>"@name"+i))+@") OR ix.is_key=1
ORDER BY sc.object_id,sc.column_id;";
                using(var rows=await command.ExecuteReaderAsync(cancel).ConfigureAwait(false))
                    while(await rows.ReadAsync(cancel).ConfigureAwait(false))
                        result.Add(new SharedColumn{ObjectId=rows.GetInt32(0),Shape=new ColumnShape{Name=rows.GetString(1),TypeName=rows.GetString(2),PrimaryKey=rows.GetBoolean(3)},Indexed=rows.GetBoolean(4)});
            }
            return result;
        }
        static Dictionary<string,ColumnShape> Unique(IEnumerable<ColumnShape> columns)
        {return (columns??new ColumnShape[0]).GroupBy(c=>c.Name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single(),StringComparer.OrdinalIgnoreCase);}
        // Dates, flags and floating-point values are indexed for filtering, not for linking tables.
        static bool KeyType(ColumnShape column)
        {
            string name=(column.TypeName??"").Split('(')[0].Trim().ToLowerInvariant();
            return new[]{"tinyint","smallint","int","bigint","decimal","numeric","char","varchar","nchar","nvarchar","uniqueidentifier"}.Contains(name);
        }
    }
}
