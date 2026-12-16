using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;

internal sealed class FakeDatabase : DbConnection
{
    ConnectionState state;
    public readonly List<FakeCommand> Commands = new List<FakeCommand>();
    public bool MissingTable;
    public bool RichColumns;
    public bool SharedKeys;
    public int DeletePermission=1;
    // Rows for the shared-column reader: object id, column, type, PK member, leading index column.
    public readonly List<object[]> SharedColumns = new List<object[]>();
    public bool SharedColumnsFail;
    public override string ConnectionString { get; set; }
    public override string Database { get { return "TestDb"; } }
    public override string DataSource { get { return "TestServer"; } }
    public override string ServerVersion { get { return "16.0"; } }
    public override ConnectionState State { get { return state; } }
    public override void Open() { state = ConnectionState.Open; }
    public override void Close() { state = ConnectionState.Closed; }
    public override void ChangeDatabase(string name) { throw new NotSupportedException(); }
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) { throw new NotSupportedException(); }
    protected override DbCommand CreateDbCommand() { var cmd = new FakeCommand(this); Commands.Add(cmd); return cmd; }
    public DataTable Result(FakeCommand cmd)
    {
        if (!cmd.CommandText.TrimStart().StartsWith("SELECT",StringComparison.OrdinalIgnoreCase)) throw new Exception("Il reader deve eseguire solo SELECT.");
        var table = new DataTable();
        if(cmd.CommandText.Contains("ja_shared_columns"))
        {
            if(SharedColumnsFail)throw new FakeDatabaseException();
            foreach(var type in new[]{typeof(int),typeof(string),typeof(string),typeof(bool),typeof(bool)})table.Columns.Add("c"+table.Columns.Count,type);
            foreach(var row in SharedColumns)table.Rows.Add(row);
        }
        else if(cmd.CommandText.Contains("ja_exec_catalog"))
        {
            foreach(var type in new[]{typeof(int),typeof(string),typeof(string),typeof(string),typeof(string),typeof(string),typeof(int),typeof(int),typeof(int),typeof(bool),typeof(bool),typeof(bool),typeof(bool)})table.Columns.Add("c"+table.Columns.Count,type);
            table.Rows.Add(101,"dbo","GetOrders","@CustomerId","sys","int",4,10,0,false,false,false,false);
            table.Rows.Add(101,"dbo","GetOrders","@Name","sys","nvarchar",100,0,0,false,false,false,false);
        }
        else if(cmd.CommandText.Contains("FROM sys.foreign_keys f JOIN"))
        {
            foreach(var type in new[]{typeof(int),typeof(string),typeof(int),typeof(int),typeof(bool),typeof(bool),typeof(string),typeof(string),typeof(string),typeof(string),typeof(int),typeof(string),typeof(string)})table.Columns.Add("c"+table.Columns.Count,type);
            table.Rows.Add(100,"FK_Orders_Customers",1,2,false,true,"dbo","Orders","crm","Customers",1,"CustomerId","Id");
            table.Rows.Add(100,"FK_Orders_Customers",1,2,false,true,"dbo","Orders","crm","Customers",2,"TenantId","TenantId");
            table.Rows.Add(101,"FK_Items_Orders",3,1,false,false,"dbo","Items","dbo","Orders",1,"OrderId","Id");
        }
        else if(cmd.CommandText.StartsWith("SELECT i.object_id,i.index_id",StringComparison.Ordinal))
        {
            table.Columns.Add("object",typeof(int));table.Columns.Add("index",typeof(int));table.Columns.Add("column",typeof(string));
            table.Rows.Add(1,1,"Id");table.Rows.Add(1,2,"CustomerId");table.Rows.Add(1,2,"TenantId");
        }
        else if(cmd.CommandText.StartsWith("SELECT DISTINCT TOP (500)",StringComparison.Ordinal) || cmd.CommandText.Contains("CHARINDEX(@term"))
        {table.Columns.Add("object",typeof(string));table.Columns.Add("detail",typeof(string));table.Rows.Add("dbo.OrderInfo","Id · int");}
        else if(cmd.CommandText.Contains("AS ja_delete_table"))
        {
            foreach(var type in new[]{typeof(int),typeof(string),typeof(string),typeof(bool),typeof(int),typeof(bool),typeof(bool),typeof(string),typeof(bool),typeof(int),typeof(bool)})table.Columns.Add("c"+table.Columns.Count,type);
            table.Rows.Add(1,"dbo","Orders",true,0,false,false,"Id",true,56,false);
            table.Rows.Add(1,"dbo","Orders",true,0,false,false,"CustomerId",false,56,false);
            table.Rows.Add(2,"crm","Customers",true,0,false,false,"Id",true,56,false);
            table.Rows.Add(3,"dbo","Items",true,0,false,false,"Id",true,56,false);
            table.Rows.Add(3,"dbo","Items",true,0,false,false,"OrderId",false,56,false);
        }
        else if(cmd.CommandText.Contains("AS ja_delete_fk"))
        {
            foreach(var type in new[]{typeof(int),typeof(string),typeof(int),typeof(int),typeof(bool),typeof(bool),typeof(int),typeof(int),typeof(string),typeof(string)})table.Columns.Add("c"+table.Columns.Count,type);
            table.Rows.Add(100,"FK_Orders_Customers",1,2,false,false,0,1,"CustomerId","Id");
            table.Rows.Add(101,"FK_Items_Orders",3,1,false,false,0,1,"OrderId","Id");
        }
        else if (cmd.CommandText.Contains("FROM sys.objects AS o"))
        {
            Type[] types={typeof(int),typeof(string),typeof(string),typeof(string),typeof(bool),typeof(string)};
            for(int i=0;i<types.Length;i++) table.Columns.Add("c"+i,types[i]);
            if (!MissingTable) table.Rows.Add(1,"dbo","Orders","U",true,DBNull.Value);
            table.Rows.Add(2,"crm","Customers","U",true,DBNull.Value);
            table.Rows.Add(3,"dbo","Items","U",true,DBNull.Value);
            if(SharedKeys)table.Rows.Add(4,"dbo","CustomersRev","U",true,DBNull.Value);
        }
        else if (cmd.CommandText.Contains("FROM sys.columns AS c"))
        {
            table.Columns.Add("name",typeof(string));table.Columns.Add("type",typeof(string));
            if(RichColumns)foreach(var type in new[]{typeof(int),typeof(int),typeof(int),typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(bool)})table.Columns.Add("rich"+table.Columns.Count,type);
            int id=(int)cmd.Parameters["@objectId"].Value;
            string[] names=id==1?new[]{"Id","CustomerId","TenantId"}:id==2?new[]{"Id","TenantId","Name"}:new[]{"Id","OrderId"};
            foreach(var name in names)
                if(RichColumns)table.Rows.Add(name,name=="Name"?"nvarchar":"int",name=="Name"?100:4,10,0,name=="Name",name=="Id",name=="TenantId",name=="Id",name=="CustomerId" || name=="OrderId",name=="Name",false);
                else table.Rows.Add(name,"int");
        }
        else
        {
            Type[] types={typeof(int),typeof(string),typeof(int),typeof(int),typeof(string),typeof(string),typeof(string),typeof(string),typeof(bool),typeof(bool),typeof(int),typeof(string),typeof(string)};
            for(int i=0;i<types.Length;i++) table.Columns.Add("c"+i,types[i]);
            table.Rows.Add(100,"FK_Orders_Customers",1,2,"dbo","Orders","crm","Customers",false,SharedKeys,1,"CustomerId","Id");
            table.Rows.Add(100,"FK_Orders_Customers",1,2,"dbo","Orders","crm","Customers",false,SharedKeys,2,"TenantId","TenantId");
            table.Rows.Add(101,"FK_Items_Orders",3,1,"dbo","Items","dbo","Orders",false,true,1,"OrderId","Id");
            if(SharedKeys)
            {
                table.Rows.Add(102,"FK_CustomersRev_Customers",4,2,"dbo","CustomersRev","crm","Customers",false,false,1,"TenantId","TenantId");
                table.Rows.Add(102,"FK_CustomersRev_Customers",4,2,"dbo","CustomersRev","crm","Customers",false,false,2,"BuyerId","Id");
                var ids=cmd.Parameters.Cast<DbParameter>().Select(p=>(int)p.Value).ToList();
                foreach(var row in table.Rows.Cast<DataRow>().Where(r=>!ids.Contains((int)r[2]) && !ids.Contains((int)r[3])).ToList())table.Rows.Remove(row);
            }
        }
        return table;
    }
}
internal sealed class FakeDatabaseException : DbException {}
internal sealed class FakeCommand : DbCommand
{
    readonly FakeDatabase owner;
    readonly FakeParameters parameters = new FakeParameters();
    public FakeCommand(FakeDatabase database) {owner=database;}
    public override string CommandText {get;set;}
    public override int CommandTimeout {get;set;}
    public override CommandType CommandType {get;set;}
    public override bool DesignTimeVisible {get;set;}
    public override UpdateRowSource UpdatedRowSource {get;set;}
    protected override DbConnection DbConnection {get {return owner;}set {throw new NotSupportedException();}}
    protected override DbParameterCollection DbParameterCollection {get {return parameters;}}
    protected override DbTransaction DbTransaction {get;set;}
    public override void Cancel() {}
    public override int ExecuteNonQuery() {throw new Exception("Non deve essere eseguito DML.");}
    public override object ExecuteScalar() {if(CommandText.Contains("AS ja_delete_permission"))return owner.DeletePermission;throw new NotSupportedException();}
    public override void Prepare() {}
    protected override DbParameter CreateDbParameter() {return new FakeParameter();}
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) {return owner.Result(this).CreateDataReader();}
}
internal sealed class FakeParameter : DbParameter
{
    public override DbType DbType {get;set;}
    public override ParameterDirection Direction {get;set;}
    public override bool IsNullable {get;set;}
    public override string ParameterName {get;set;}
    public override string SourceColumn {get;set;}
    public override object Value {get;set;}
    public override bool SourceColumnNullMapping {get;set;}
    public override int Size {get;set;}
    public override void ResetDbType() {}
}
internal sealed class FakeParameters : DbParameterCollection
{
    readonly List<DbParameter> items=new List<DbParameter>();
    public override int Count {get {return items.Count;}}
    public override object SyncRoot {get {return ((ICollection)items).SyncRoot;}}
    public override int Add(object value) {items.Add((DbParameter)value);return items.Count-1;}
    public override void AddRange(Array values) {foreach(var value in values) Add(value);}
    public override void Clear() {items.Clear();}
    public override bool Contains(object value) {return items.Contains((DbParameter)value);}
    public override bool Contains(string value) {return IndexOf(value)>=0;}
    public override void CopyTo(Array array,int index) {((ICollection)items).CopyTo(array,index);}
    public override IEnumerator GetEnumerator() {return items.GetEnumerator();}
    public override int IndexOf(object value) {return items.IndexOf((DbParameter)value);}
    public override int IndexOf(string value) {return items.FindIndex(p=>p.ParameterName==value);}
    public override void Insert(int index,object value) {items.Insert(index,(DbParameter)value);}
    public override void Remove(object value) {items.Remove((DbParameter)value);}
    public override void RemoveAt(int index) {items.RemoveAt(index);}
    public override void RemoveAt(string name) {items.RemoveAt(IndexOf(name));}
    protected override DbParameter GetParameter(int index) {return items[index];}
    protected override DbParameter GetParameter(string name) {return items[IndexOf(name)];}
    protected override void SetParameter(int index,DbParameter value) {items[index]=value;}
    protected override void SetParameter(string name,DbParameter value) {items[IndexOf(name)]=value;}
}
