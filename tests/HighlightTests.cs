using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using JoinAssist;

static class HighlightTests
{
    static int checks;
    static void Check(bool ok, string text) { checks++; if (!ok) throw new Exception("Highlights: " + text); }

    static string Show(string sql, IEnumerable<HighlightSpan> spans)
    {
        return string.Join(" ", spans.OrderBy(s => s.Start).Select(s =>
            (s.Kind == HighlightKind.Pair ? "P" : s.Kind == HighlightKind.Unmatched ? "U" : s.Kind == HighlightKind.Definition ? "D" : "O") + ":" + sql.Substring(s.Start, s.Length)));
    }

    // '|' marks the caret; '^' (optional) marks every highlight the analysis must return, in order.
    static string Pairs(string sample)
    {
        int caret = sample.IndexOf('|'); string sql = sample.Remove(caret, 1);
        return Show(sql, SqlHighlights.Pairs(sql, caret));
    }

    static string Occurrences(string sample)
    {
        int caret = sample.IndexOf('|'); string sql = sample.Remove(caret, 1);
        return Show(sql, SqlHighlights.Occurrences(sql, caret, caret, 0));
    }

    static void Expect(string actual, string expected, string label) { Check(actual == expected, label + " → «" + actual + "», atteso «" + expected + "»"); }

    static int Offsets(string sql, string text, int occurrence)
    {
        int at = -1;
        for (int n = 0; n <= occurrence; n++) at = sql.IndexOf(text, at + 1, StringComparison.Ordinal);
        return at;
    }

    static string PairsAt(string sql, string text, int occurrence = 0, int shift = 0)
    { return Show(sql, SqlHighlights.Pairs(sql, Offsets(sql, text, occurrence) + shift)); }

    internal static void Run()
    {
        Parentheses(); Blocks(); Transactions(); Names(); Settings();
        Console.WriteLine("PASS: " + checks + " highlight checks (parentheses, BEGIN/END, CASE, TRY/CATCH, nested transactions and savepoints, IF/ELSE and CATCH branches, alias scopes, variables per batch and settings).");
    }

    static void Parentheses()
    {
        Expect(Pairs("SELECT COUNT(|*) FROM t"), "P:( P:)", "caret after (");
        Expect(Pairs("SELECT COUNT|(*) FROM t"), "P:( P:)", "caret before (");
        Expect(Pairs("SELECT COUNT(*)| FROM t"), "P:( P:)", "caret after )");
        Expect(Pairs("SELECT (a + (b|)) FROM t"), "P:( P:)", "nested: inner pair");
        Expect(Show("SELECT (a + (b))", SqlHighlights.Pairs("SELECT (a + (b))", 16)), "P:( P:)", "nested: outer pair after last )");
        Check(SqlHighlights.Pairs("SELECT (a + (b))", 16).Min(s => s.Start) == 7, "outer pair starts at the first (");
        Expect(Pairs("SELECT '(' + (|a) -- )"), "P:( P:)", "strings and comments ignored");
        Check(SqlHighlights.Pairs("SELECT '(' + (a) -- )", 14).Select(s => s.Start).SequenceEqual(new[] { 13, 15 }), "real parentheses chosen");
        Expect(Pairs("SELECT a)|"), "U:)", "unmatched closing parenthesis");
        Expect(Pairs("SELECT COUNT(|"), "U:(", "unmatched opening parenthesis");
        Expect(Pairs("SEL|ECT a FROM t"), "", "plain keyword has no pair");
        Expect(Pairs("SELECT (a)\nGO\nSELECT (|b"), "U:(", "GO closes parentheses of the previous batch");
    }

    static void Blocks()
    {
        Expect(Pairs("IF 1=1\nBE|GIN\n SELECT 1\nEND"), "P:BEGIN P:END", "BEGIN / END");
        Expect(Pairs("SELECT CASE WHEN a=1 THEN 'x' ELSE 'y' E|ND FROM t"), "P:CASE P:END", "CASE / END");
        string nested = "BEGIN SELECT CASE WHEN 1=1 THEN 1 END; END";
        Expect(PairsAt(nested, "END", 1, 1), "P:BEGIN P:END", "CASE inside BEGIN keeps the outer END");
        Check(SqlHighlights.Pairs(nested, nested.LastIndexOf("END") + 1).Max(s => s.Start) == nested.LastIndexOf("END"), "outer END is the last one");
        Expect(PairsAt(nested, "CASE", 0, 1), "P:CASE P:END", "CASE pairs with the first END");
        string tryCatch = "BEGIN TRY SELECT 1 END TRY BEGIN CATCH SELECT 2 END CATCH";
        Expect(PairsAt(tryCatch, "TRY", 0, 1), "P:BEGIN TRY P:END TRY", "BEGIN TRY / END TRY");
        Expect(PairsAt(tryCatch, "END CATCH", 0, 1), "P:BEGIN CATCH P:END CATCH", "BEGIN CATCH / END CATCH");
        Expect(Pairs("SELECT 1\nE|ND"), "U:END", "END without BEGIN");
        Expect(Pairs("BE|GIN\nSELECT 1\nGO\nEND"), "U:BEGIN", "BEGIN cannot cross GO");
        Expect(Pairs("WHILE @i < 3\nBEGIN\n IF @i = 1 BEGIN SET @i = 2 END ELSE BEGIN SET @i = 3 E|ND\nEND"), "P:BEGIN P:END", "ELSE block pairs with its own BEGIN");
        Check(Show("BEGIN\nEND", SqlHighlights.Pairs("BEGIN\nEND", 0)) == "P:BEGIN P:END", "caret at start of BEGIN");
        Expect(Pairs("BEGIN DIALOG @h FROM SERVICE s TO SERVICE 't';\nEND CONVERSATION @h;\nBE|GIN SELECT 1 END"), "P:BEGIN P:END", "Service Broker DIALOG/CONVERSATION are not blocks");
    }

    static void Transactions()
    {
        string nested = "BEGIN TRAN\n  BEGIN TRAN\n  COMMIT\nCOMMIT";
        Check(Show(nested, SqlHighlights.Pairs(nested, 2)) == "P:BEGIN TRAN P:COMMIT", "outer BEGIN TRAN");
        Check(SqlHighlights.Pairs(nested, 2).Max(s => s.Start) == nested.LastIndexOf("COMMIT"), "outer transaction ends with the last COMMIT");
        Check(SqlHighlights.Pairs(nested, nested.IndexOf("BEGIN", 3) + 2).Max(s => s.Start) == nested.IndexOf("COMMIT"), "inner transaction ends with the first COMMIT");
        Check(SqlHighlights.Pairs(nested, nested.IndexOf("COMMIT") + 1).Min(s => s.Start) == nested.IndexOf("BEGIN", 3), "first COMMIT closes the inner BEGIN TRAN");

        string all = "BEGIN TRAN a\nBEGIN TRANSACTION b\nROLLBACK";
        Expect(PairsAt(all, "ROLLBACK", 0, 2), "P:BEGIN TRAN P:BEGIN TRANSACTION P:ROLLBACK", "ROLLBACK ends every open transaction");

        string ifElse = "BEGIN TRAN\nUPDATE t SET a = 1\nIF @@ERROR <> 0 ROLLBACK ELSE COMMIT";
        Expect(PairsAt(ifElse, "BEGIN", 0, 1), "P:BEGIN TRAN P:ROLLBACK P:COMMIT", "IF / ELSE alternatives both close the transaction");

        string early = "BEGIN TRAN\nIF @@ERROR <> 0 BEGIN ROLLBACK RETURN END\nUPDATE t SET a = 1\nCOMMIT TRAN";
        Expect(PairsAt(early, "BEGIN", 0, 1), "P:BEGIN TRAN P:ROLLBACK P:COMMIT TRAN", "conditional ROLLBACK keeps the later COMMIT");
        Expect(PairsAt(early, "COMMIT", 0, 1), "P:BEGIN TRAN P:COMMIT TRAN", "COMMIT after conditional ROLLBACK");
        Expect(PairsAt(early, "BEGIN ROLLBACK", 0, 1), "P:BEGIN P:END", "IF block BEGIN / END");

        string tryCatch = "BEGIN TRY\n BEGIN TRAN\n UPDATE t SET a = 1\n COMMIT TRAN\nEND TRY\nBEGIN CATCH\n IF @@TRANCOUNT > 0 ROLLBACK TRAN;\n THROW;\nEND CATCH\nBEGIN TRANSACTION\nCOMMIT";
        Expect(PairsAt(tryCatch, "BEGIN TRAN", 0, 7), "P:BEGIN TRAN P:COMMIT TRAN P:ROLLBACK TRAN", "TRY COMMIT and CATCH ROLLBACK close the same transaction");
        Expect(PairsAt(tryCatch, "ROLLBACK", 0, 1), "P:BEGIN TRAN P:ROLLBACK TRAN", "CATCH ROLLBACK does not reach later transactions");
        Expect(PairsAt(tryCatch, "BEGIN TRANSACTION", 0, 7), "P:BEGIN TRANSACTION P:COMMIT", "transaction after TRY/CATCH");

        string xact = "BEGIN TRY BEGIN TRAN; SELECT 1; COMMIT; END TRY BEGIN CATCH IF XACT_STATE() = -1 ROLLBACK; IF XACT_STATE() = 1 COMMIT; END CATCH";
        Expect(PairsAt(xact, "BEGIN TRAN", 0, 7), "P:BEGIN TRAN P:COMMIT P:ROLLBACK P:COMMIT", "XACT_STATE branches in CATCH");

        string save = "BEGIN TRAN\nSAVE TRAN sp1\nUPDATE t SET a = 1\nROLLBACK TRAN sp1\nCOMMIT";
        Expect(PairsAt(save, "ROLLBACK", 0, 1), "P:SAVE TRAN P:ROLLBACK TRAN", "ROLLBACK to savepoint");
        Expect(PairsAt(save, "BEGIN", 0, 1), "P:BEGIN TRAN P:COMMIT", "savepoint ROLLBACK keeps the transaction open");
        Expect(PairsAt("SAVE TRAN sp; SELECT 1", "SAVE", 0, 1), "", "unused savepoint is not an error");

        Expect(Pairs("UPDATE t SET a = 1\nCOM|MIT"), "U:COMMIT", "COMMIT without transaction");
        Expect(Pairs("BEGIN TR|AN\nUPDATE t SET a = 1"), "U:BEGIN TRAN", "transaction never closed");
        Expect(PairsAt("BEGIN TRAN\nGO\nUPDATE t SET a = 1\nGO\nCOMMIT", "COMMIT", 0, 1), "P:BEGIN TRAN P:COMMIT", "transactions cross GO");
        Expect(PairsAt("BEGIN\nTRAN\nCOMMIT WORK", "COMMIT", 0, 1), "P:BEGIN P:TRAN P:COMMIT WORK", "keywords split across lines");
        Expect(PairsAt("BEGIN DISTRIBUTED TRANSACTION\nCOMMIT TRANSACTION", "COMMIT", 0, 1), "P:BEGIN DISTRIBUTED TRANSACTION P:COMMIT TRANSACTION", "distributed transaction");
        Expect(PairsAt("DROP TABLE IF EXISTS t;\nBEGIN TRAN\nIF @x = 1 COMMIT ELSE ROLLBACK", "BEGIN", 0, 1), "P:BEGIN TRAN P:COMMIT P:ROLLBACK", "DROP ... IF EXISTS is not an IF statement");

        string chain = "BEGIN TRAN\nIF @a = 1\n  IF @b = 1 COMMIT ELSE ROLLBACK\nELSE COMMIT";
        Expect(PairsAt(chain, "BEGIN", 0, 1), "P:BEGIN TRAN P:COMMIT P:ROLLBACK P:COMMIT", "nested IF / ELSE");
        string caseElse = "BEGIN TRAN\nIF @a = 1 BEGIN SELECT CASE WHEN 1 = 1 THEN 1 ELSE 2 END; COMMIT END\nELSE ROLLBACK";
        Expect(PairsAt(caseElse, "BEGIN", 0, 1), "P:BEGIN TRAN P:COMMIT P:ROLLBACK", "CASE ELSE is not the IF ELSE");
        string condition = "BEGIN TRAN\nIF EXISTS (SELECT 1 FROM t WHERE a = (SELECT MAX(a) FROM t)) COMMIT ELSE ROLLBACK\nBEGIN TRAN\nCOMMIT";
        Expect(PairsAt(condition, "BEGIN", 0, 1), "P:BEGIN TRAN P:COMMIT P:ROLLBACK", "subqueries in the IF condition");
        Expect(PairsAt(condition, "BEGIN", 1, 1), "P:BEGIN TRAN P:COMMIT", "next transaction after IF / ELSE");
        string rethrow = "BEGIN TRY BEGIN TRAN COMMIT END TRY BEGIN CATCH ROLLBACK TRAN\nTHROW END CATCH";
        Expect(PairsAt(rethrow, "ROLLBACK", 0, 1), "P:BEGIN TRAN P:ROLLBACK TRAN", "THROW after ROLLBACK TRAN is not a savepoint name");
        Expect(PairsAt(rethrow, "END CATCH", 0, 1), "P:BEGIN CATCH P:END CATCH", "THROW keeps END CATCH paired");
        string named = "begin tran t\n    begin tran f\n    rollback tran f\nrollback tran t";
        Expect(PairsAt(named, "rollback tran f", 0, 2), "U:rollback tran", "ROLLBACK TRAN with an inner transaction name is error 6401");
        Expect(PairsAt(named, "rollback tran t", 0, 2), "P:begin tran P:begin tran P:rollback tran", "ROLLBACK TRAN outermost name ends both transactions");
        Expect(PairsAt(named, "begin tran f", 0, 2), "P:begin tran P:rollback tran", "inner transaction is ended by the outer-name ROLLBACK");
        Check(SqlHighlights.Pairs(named, named.IndexOf("begin tran f") + 2).Max(x => x.Start) == named.IndexOf("rollback tran t"), "inner BEGIN TRAN pairs with the last ROLLBACK, not the failing one");
        Expect(PairsAt("BEGIN TRAN T\nROLLBACK TRAN t", "ROLLBACK", 0, 1), "U:ROLLBACK TRAN", "transaction names are case-sensitive");
        Expect(PairsAt("BEGIN TRAN T\nROLLBACK TRAN x", "ROLLBACK", 0, 1), "U:ROLLBACK TRAN", "unknown name is an error");
        Expect(PairsAt("BEGIN TRAN T\nROLLBACK TRAN [T]", "ROLLBACK", 0, 1), "P:BEGIN TRAN P:ROLLBACK TRAN", "bracketed outer name");
        Expect(PairsAt("BEGIN TRAN @t\nBEGIN TRAN\nROLLBACK TRAN @t", "ROLLBACK", 0, 1), "P:BEGIN TRAN P:BEGIN TRAN P:ROLLBACK TRAN", "variable names cannot be checked: all transactions");
        Expect(PairsAt("BEGIN TRAN\nSAVE TRAN s\nROLLBACK TRAN S\nCOMMIT", "ROLLBACK", 0, 1), "U:ROLLBACK TRAN", "savepoint names are case-sensitive");
        Expect(PairsAt("BEGIN TRAN\nCOMMIT TRAN anything", "COMMIT", 0, 1), "P:BEGIN TRAN P:COMMIT TRAN", "COMMIT ignores the name");
        Check(SqlHighlights.Pairs(new string('(', SqlHighlights.MaxLength + 1), 1).Count == 0, "very large text is skipped");
    }

    static void Names()
    {
        string sql = "SELECT o.Id, o.Name FROM Orders o JOIN Items i ON i.OrderId = |o.Id";
        Expect(Occurrences(sql), "O:o O:o D:o O:o", "alias references and definition");
        Expect(Occurrences("SELECT o.Id FROM Orders o;\nSELECT o.Id FROM Items |o"), "O:o D:o", "alias limited to its query");
        string shadow = "SELECT o.Id FROM Orders o WHERE EXISTS (SELECT 1 FROM Items o WHERE o.X = 1) AND |o.Y = 2";
        int caret = shadow.IndexOf('|'); string text = shadow.Remove(caret, 1);
        var outer = SqlHighlights.Occurrences(text, caret, caret, 0);
        Check(outer.Count == 3 && outer.All(s => s.Start < text.IndexOf("EXISTS") || s.Start > text.IndexOf("AND")), "inner alias with the same name is excluded");
        Expect(Occurrences("SELECT 1 FROM Orders o WHERE EXISTS (SELECT 1 FROM Items i WHERE i.OrderId = |o.Id)"), "D:o O:o", "correlated subquery uses the outer alias");
        Expect(Occurrences("UPDATE |o SET o.Flag = 1 FROM Orders o"), "O:o O:o D:o", "UPDATE target alias");
        Expect(Occurrences("SELECT Name FROM Orders WHERE |Name = 'Name' -- Name"), "O:Name O:Name", "plain name, strings and comments ignored");
        Expect(Occurrences("SELECT [name], NAME, \"Name\" FROM t WHERE |name = 1"), "O:[name] O:NAME O:\"Name\" O:name", "brackets, quotes and case");
        Expect(Occurrences("DECLARE @x int = 1;\nSELECT |@x\nGO\nDECLARE @x int\nSELECT @x"), "D:@x O:@x", "variables are limited to their batch");
        Expect(Occurrences("DECLARE @a int, @b varchar(10), @c int;\nSELECT @a + |@c"), "D:@c O:@c", "DECLARE list definition");
        Expect(Occurrences("CREATE PROCEDURE p @id int, @name nvarchar(20) = NULL AS SELECT |@name"), "D:@name O:@name", "procedure parameter definition");
        Expect(Occurrences("EXEC p @x = 1, @y = 2; SELECT |@y"), "O:@y O:@y", "EXEC named argument is not a definition");
        Expect(Occurrences("CREATE TABLE #t (a int);\nINSERT INTO #t VALUES (1);\nSELECT * FROM |#t"), "D:#t O:#t O:#t", "temporary table definition");
        Expect(Occurrences("SELECT a INTO #x FROM t;\nSELECT * FROM |#x"), "D:#x O:#x", "SELECT INTO definition");
        Expect(Occurrences("WITH cte AS (SELECT 1 a) SELECT * FROM |cte"), "D:cte O:cte", "CTE definition");
        Expect(Occurrences("SEL|ECT a FROM t WHERE a = 1 SELECT 2"), "", "keywords are not highlighted");
        Expect(Occurrences("SELECT |a FROM t"), "", "a single occurrence is not highlighted");
        Expect(Occurrences("BEGIN TRY SELECT 1 END T|RY"), "", "TRY keyword is not a name");
        string selected = "SELECT Name, Name FROM t";
        Check(SqlHighlights.Occurrences(selected, 11, 7, 4).Count == 2, "selection of a whole name");
        Check(SqlHighlights.Occurrences(selected, 10, 7, 3).Count == 0, "partial selection stays with SSMS");
        Expect(Occurrences("SELECT c.Id FROM Customers c WHERE c.c = |c.Id"), "O:c D:c O:c O:c", "column with the alias name is not a reference");
        Expect(Occurrences("SELECT c.Id FROM Customers c WHERE c.|c = c.Id"), "O:c O:c O:c O:c O:c", "caret on that column falls back to plain matching");
    }

    static void Settings()
    {
        var defaults = new Preferences();
        Check(defaults.HighlightOccurrences && defaults.HighlightPairs, "highlights on by default");
        var round = new JavaScriptSerializer().Deserialize<Preferences>(new JavaScriptSerializer().Serialize(new Preferences { HighlightOccurrences = false, HighlightPairs = false }));
        Check(!round.HighlightOccurrences && !round.HighlightPairs, "highlight settings serialization");
        var old = new JavaScriptSerializer().Deserialize<Preferences>("{\"Automatic\":true}");
        Check(old.HighlightOccurrences && old.HighlightPairs, "older settings files enable highlights");
    }
}
