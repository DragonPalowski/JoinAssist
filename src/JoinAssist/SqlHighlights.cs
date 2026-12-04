using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace JoinAssist
{
    public enum HighlightKind { Occurrence, Definition, Pair, Unmatched }

    public struct HighlightSpan
    {
        public readonly int Start, Length;
        public readonly HighlightKind Kind;
        public HighlightSpan(int start, int length, HighlightKind kind) { Start = start; Length = length; Kind = kind; }
        public override string ToString() { return Kind + "@" + Start + "+" + Length; }
    }

    // Editor-independent caret highlights. Pairs use lexical tokens only; occurrences use the
    // cached scope parse only to recognise table aliases. Nothing is executed or edited.
    public static class SqlHighlights
    {
        internal const int MaxLength = 500000;

        public static List<HighlightSpan> Pairs(string sql, int caret)
        {
            var result = new List<HighlightSpan>();
            if (sql == null || sql.Length > MaxLength || caret < 0 || caret > sql.Length) return result;
            var tokens = SqlAnalysis.Tokens(sql).Where(SqlAnalysis.Significant).ToList();
            var scan = new PairScan(sql, tokens); scan.Run();
            var element = scan.At(caret);
            if (element == null) return result;
            if (element.Partners.Count == 0)
            {
                if (element.Role != Role.Save) scan.Emit(element, HighlightKind.Unmatched, result);
                return result;
            }
            scan.Emit(element, HighlightKind.Pair, result);
            foreach (var partner in element.Partners.OrderBy(p => p.Start)) scan.Emit(partner, HighlightKind.Pair, result);
            return result;
        }

        public static List<HighlightSpan> Occurrences(string sql, int caret, int selectionStart, int selectionLength)
        {
            var empty = new List<HighlightSpan>();
            if (sql == null || sql.Length > MaxLength || caret < 0 || caret > sql.Length) return empty;
            var tokens = SqlAnalysis.Tokens(sql).Where(SqlAnalysis.Significant).ToList();
            int target = -1;
            if (selectionLength > 0)
            {
                // A selection counts only when it is exactly one name: other text stays with SSMS.
                target = tokens.FindIndex(t => t.Offset == selectionStart && t.Text.Length == selectionLength);
                if (target < 0 || !IsName(tokens, target)) return empty;
            }
            else
            {
                // Inside a name first, then a name just before the caret, then one just after it.
                int rank = 3;
                for (int k = 0; k < tokens.Count && tokens[k].Offset <= caret; k++)
                {
                    int start = tokens[k].Offset, end = start + tokens[k].Text.Length;
                    int r = start < caret && caret < end ? 0 : end == caret ? 1 : start == caret ? 2 : 3;
                    if (r < rank && IsName(tokens, k)) { rank = r; target = k; }
                }
                if (target < 0) return empty;
            }
            string key = Key(tokens[target]);
            bool variable = tokens[target].TokenType == TSqlTokenType.Variable;
            if (!variable)
            {
                var alias = AliasOccurrences(sql, tokens, target, key);
                if (alias != null) return alias.Count >= 2 ? alias : empty;
            }
            int from = 0, to = sql.Length;
            if (variable && !key.StartsWith("@@", StringComparison.Ordinal))
            {
                // A local variable exists only in its batch: GO starts a new one.
                foreach (var go in SqlAnalysis.Tokens(sql).Where(t => t.TokenType == TSqlTokenType.Go))
                {
                    if (go.Offset < tokens[target].Offset) from = go.Offset + go.Text.Length;
                    else { to = go.Offset; break; }
                }
            }
            var result = new List<HighlightSpan>();
            for (int k = 0; k < tokens.Count; k++)
            {
                var t = tokens[k];
                if (t.Offset < from || t.Offset >= to || !IsName(tokens, k) || !string.Equals(Key(t), key, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new HighlightSpan(t.Offset, t.Text.Length, IsDefinition(tokens, k) ? HighlightKind.Definition : HighlightKind.Occurrence));
            }
            return result.Count >= 2 ? result : empty;
        }

        static List<HighlightSpan> AliasOccurrences(string sql, List<TSqlParserToken> tokens, int target, string key)
        {
            ScopeIndex index;
            try { index = SqlAnalysis.ParseIndex(sql); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException) { return null; }
            int position = tokens[target].Offset;
            ScopeNode defining = null; List<Identifier> definitions = null;
            foreach (var scope in index.Scopes.Where(s => Inside(s, position)).OrderBy(s => s.Query.FragmentLength))
            {
                var found = Aliases(scope).Where(a => string.Equals(a.Value, key, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count > 0) { defining = scope; definitions = found; break; }
            }
            if (defining == null) return null;
            int start = defining.Query.StartOffset, end = start + defining.Query.FragmentLength;
            // An inner query that declares the same alias hides the outer one.
            var hidden = index.Scopes.Where(s => s.Query.StartOffset >= start && s.Query.StartOffset + s.Query.FragmentLength <= end &&
                !ReferenceEquals(s.Query, defining.Query) && Aliases(s).Any(a => string.Equals(a.Value, key, StringComparison.OrdinalIgnoreCase))).ToList();
            var result = new List<HighlightSpan>();
            bool includesTarget = false;
            for (int k = 0; k < tokens.Count; k++)
            {
                var t = tokens[k];
                if (t.Offset < start || t.Offset >= end || !IsName(tokens, k) || !string.Equals(Key(t), key, StringComparison.OrdinalIgnoreCase)) continue;
                if (hidden.Any(s => Inside(s, t.Offset))) continue;
                bool definition = definitions.Any(d => d.StartOffset == t.Offset);
                bool qualifier = k + 1 < tokens.Count && tokens[k + 1].TokenType == TSqlTokenType.Dot;
                bool target2 = k > 0 && (tokens[k - 1].TokenType == TSqlTokenType.Update || tokens[k - 1].TokenType == TSqlTokenType.Delete);
                if (!definition && !qualifier && !target2) continue;
                if (k == target) includesTarget = true;
                result.Add(new HighlightSpan(t.Offset, t.Text.Length, definition ? HighlightKind.Definition : HighlightKind.Occurrence));
            }
            // The caret word is not used as this alias (for example a column with the same name).
            return includesTarget ? result : null;
        }

        static bool Inside(ScopeNode scope, int position)
        { return scope.Query.StartOffset <= position && position < scope.Query.StartOffset + scope.Query.FragmentLength; }

        static IEnumerable<Identifier> Aliases(ScopeNode scope)
        {
            if (scope.Query.FromClause == null) return Enumerable.Empty<Identifier>();
            var list = new List<Identifier>();
            foreach (var table in scope.Query.FromClause.TableReferences) Aliases(table, list);
            return list;
        }

        static void Aliases(TableReference table, List<Identifier> list)
        {
            var join = table as JoinTableReference;
            if (join != null) { Aliases(join.FirstTableReference, list); Aliases(join.SecondTableReference, list); return; }
            var parenthesis = table as JoinParenthesisTableReference;
            if (parenthesis != null) { Aliases(parenthesis.Join, list); return; }
            var aliased = table as TableReferenceWithAlias;
            if (aliased != null && aliased.Alias != null) list.Add(aliased.Alias);
        }

        static string Key(TSqlParserToken token)
        { return token.TokenType == TSqlTokenType.Variable ? token.Text : SqlName.Decode(token.Text); }

        static bool Word(List<TSqlParserToken> tokens, int index, params string[] words)
        {
            return index >= 0 && index < tokens.Count && tokens[index].TokenType == TSqlTokenType.Identifier &&
                words.Any(w => string.Equals(tokens[index].Text, w, StringComparison.OrdinalIgnoreCase));
        }

        static TSqlTokenType Type(List<TSqlParserToken> tokens, int index)
        { return index >= 0 && index < tokens.Count ? tokens[index].TokenType : TSqlTokenType.EndOfFile; }

        static bool IsName(List<TSqlParserToken> tokens, int index)
        {
            var t = tokens[index];
            switch (t.TokenType)
            {
                case TSqlTokenType.Variable:
                case TSqlTokenType.QuotedIdentifier:
                    return true;
                case TSqlTokenType.AsciiStringOrQuotedIdentifier:
                    return t.Text.StartsWith("\"", StringComparison.Ordinal);
                case TSqlTokenType.Identifier:
                    // Words the lexer reports as identifiers but which belong to statement keywords.
                    var previous = Type(tokens, index - 1);
                    if ((previous == TSqlTokenType.Begin || previous == TSqlTokenType.End) && Word(tokens, index, "TRY", "CATCH", "DIALOG", "CONVERSATION", "ATOMIC")) return false;
                    if ((previous == TSqlTokenType.Commit || previous == TSqlTokenType.Rollback) && Word(tokens, index, "WORK")) return false;
                    return true;
                default:
                    return false;
            }
        }

        static bool IsDefinition(List<TSqlParserToken> tokens, int index)
        {
            var previous = Type(tokens, index - 1);
            var t = tokens[index];
            if (t.TokenType == TSqlTokenType.Variable)
            {
                if (previous == TSqlTokenType.Declare) return true;
                if (previous != TSqlTokenType.Comma && previous != TSqlTokenType.Procedure && previous != TSqlTokenType.Proc && previous != TSqlTokenType.Function &&
                    previous != TSqlTokenType.LeftParenthesis && previous != TSqlTokenType.Identifier && previous != TSqlTokenType.QuotedIdentifier && previous != TSqlTokenType.Dot) return false;
                // DECLARE lists and routine parameters: walk back to the statement keyword.
                int depth = 0;
                for (int k = index - 1, steps = 0; k >= 0 && steps < 400; k--, steps++)
                {
                    var type = tokens[k].TokenType;
                    if (type == TSqlTokenType.RightParenthesis) depth++;
                    else if (type == TSqlTokenType.LeftParenthesis) { if (depth == 0 && k > 0 && Type(tokens, k - 1) != TSqlTokenType.Identifier && Type(tokens, k - 1) != TSqlTokenType.QuotedIdentifier && Type(tokens, k - 1) != TSqlTokenType.Dot) return false; depth = Math.Max(0, depth - 1); }
                    else if (depth > 0) continue;
                    else if (type == TSqlTokenType.Declare) return true;
                    else if (type == TSqlTokenType.Procedure || type == TSqlTokenType.Proc || type == TSqlTokenType.Function) return true;
                    else if (type == TSqlTokenType.Semicolon || type == TSqlTokenType.Go || type == TSqlTokenType.As || StatementStart(tokens, k)) return false;
                }
                return false;
            }
            if (t.Text.StartsWith("#", StringComparison.Ordinal))
            {
                if (previous == TSqlTokenType.Table && Type(tokens, index - 2) == TSqlTokenType.Create) return true;
                if (previous == TSqlTokenType.Into && Type(tokens, index - 2) != TSqlTokenType.Insert && Type(tokens, index - 2) != TSqlTokenType.Merge) return true;
                return false;
            }
            if (previous == TSqlTokenType.With && (Type(tokens, index + 1) == TSqlTokenType.As || Type(tokens, index + 1) == TSqlTokenType.LeftParenthesis)) return true;
            if (previous == TSqlTokenType.Comma && Type(tokens, index + 1) == TSqlTokenType.As && Type(tokens, index + 2) == TSqlTokenType.LeftParenthesis) return true;
            return false;
        }

        static readonly HashSet<TSqlTokenType> statementStarts = new HashSet<TSqlTokenType>
        {
            TSqlTokenType.Begin, TSqlTokenType.Commit, TSqlTokenType.Rollback, TSqlTokenType.Save, TSqlTokenType.If, TSqlTokenType.While,
            TSqlTokenType.Select, TSqlTokenType.Insert, TSqlTokenType.Update, TSqlTokenType.Delete, TSqlTokenType.Merge, TSqlTokenType.Set,
            TSqlTokenType.Print, TSqlTokenType.Return, TSqlTokenType.Exec, TSqlTokenType.Execute, TSqlTokenType.Declare, TSqlTokenType.Raiserror,
            TSqlTokenType.Truncate, TSqlTokenType.Drop, TSqlTokenType.Create, TSqlTokenType.Alter, TSqlTokenType.GoTo, TSqlTokenType.Break,
            TSqlTokenType.Continue, TSqlTokenType.WaitFor, TSqlTokenType.Use, TSqlTokenType.Fetch, TSqlTokenType.Open, TSqlTokenType.Close,
            TSqlTokenType.Deallocate, TSqlTokenType.Bulk, TSqlTokenType.Grant, TSqlTokenType.Deny, TSqlTokenType.Revoke, TSqlTokenType.Kill,
            TSqlTokenType.Dbcc, TSqlTokenType.Backup, TSqlTokenType.Restore, TSqlTokenType.Checkpoint, TSqlTokenType.With,
            TSqlTokenType.ReadText, TSqlTokenType.WriteText, TSqlTokenType.UpdateText, TSqlTokenType.SetUser, TSqlTokenType.Shutdown,
            TSqlTokenType.Reconfigure, TSqlTokenType.Revert
        };

        static bool StatementStart(List<TSqlParserToken> tokens, int index)
        { return statementStarts.Contains(tokens[index].TokenType) || Word(tokens, index, "THROW"); }

        enum Role { Paren, Block, Case, Try, Catch, TranBegin, TranEnd, Save }
        enum Branch { Opaque, Block, Tran, If }

        sealed class Element
        {
            internal int First, Last, Start, End;
            internal Role Role;
            internal string Name;
            internal readonly List<Element> Partners = new List<Element>();
        }

        sealed class Frame
        {
            internal Element Open;
            internal Role Role;
            internal List<Element> Snapshot, After;
            internal readonly List<Element> Begun = new List<Element>();
        }

        // One IF statement while its branches are being read. Transaction state is a set of
        // BEGIN TRAN elements that may still be open; branches are merged, not guessed.
        sealed class Condition
        {
            internal int Index, Depth, Paren, BranchIndex = -1, ElseIndex = -1;
            internal List<Element> Snapshot, ThenState;
            internal bool Started, InElse, Guard;
            internal Branch Branch;
            internal Frame Block;
            internal Condition Nested;
            internal bool AwaitCatch;
        }

        sealed class PairScan
        {
            readonly string sql;
            readonly List<TSqlParserToken> s;
            readonly List<Element> elements = new List<Element>();
            readonly Stack<Element> parens = new Stack<Element>();
            readonly List<Frame> blocks = new List<Frame>();
            readonly List<Condition> conditions = new List<Condition>();
            readonly Dictionary<string, List<Element>> savepoints = new Dictionary<string, List<Element>>(StringComparer.Ordinal);
            List<Element> open = new List<Element>();
            Frame pendingCatch;

            internal PairScan(string text, List<TSqlParserToken> tokens) { sql = text; s = tokens; }

            TSqlTokenType T(int i) { return Type(s, i); }
            bool IsTran(int i) { return T(i) == TSqlTokenType.Tran || T(i) == TSqlTokenType.Transaction; }
            // A transaction or savepoint name; THROW on the next line starts a statement instead.
            bool NameAt(int i) { var t = T(i); return (t == TSqlTokenType.Identifier || t == TSqlTokenType.QuotedIdentifier || t == TSqlTokenType.Variable || t == TSqlTokenType.AsciiStringOrQuotedIdentifier) && !Word(s, i, "THROW"); }

            Element Add(int first, int last, Role role)
            {
                var e = new Element { First = first, Last = last, Role = role, Start = s[first].Offset, End = s[last].Offset + s[last].Text.Length };
                elements.Add(e); return e;
            }

            static void Link(Element a, Element b)
            {
                if (ReferenceEquals(a, b)) return;
                if (!a.Partners.Contains(b)) a.Partners.Add(b);
                if (!b.Partners.Contains(a)) b.Partners.Add(a);
            }

            static List<Element> Merge(IEnumerable<Element> a, IEnumerable<Element> b)
            { return a.Concat(b).Distinct().OrderBy(e => e.Start).ToList(); }

            internal void Run()
            {
                for (int i = 0; i < s.Count; i++)
                {
                    if (T(i) == TSqlTokenType.Go) { EndBatch(); continue; }
                    StartBranches(i);
                    int last = Step(i);
                    AfterStep(i, last);
                    i = last;
                }
                EndBatch();
            }

            int Step(int i)
            {
                switch (T(i))
                {
                    case TSqlTokenType.LeftParenthesis:
                        parens.Push(Add(i, i, Role.Paren)); return i;
                    case TSqlTokenType.RightParenthesis:
                    {
                        var close = Add(i, i, Role.Paren);
                        if (parens.Count > 0) Link(parens.Pop(), close);
                        return i;
                    }
                    case TSqlTokenType.Case:
                        blocks.Add(new Frame { Open = Add(i, i, Role.Case), Role = Role.Case }); return i;
                    case TSqlTokenType.Begin: return Begin(i);
                    case TSqlTokenType.End: return End(i);
                    case TSqlTokenType.Commit:
                    {
                        int last = IsTran(i + 1) || Word(s, i + 1, "WORK") ? i + 1 : i;
                        var e = Add(i, last, Role.TranEnd);
                        // COMMIT always ends the innermost transaction; a name is ignored by SQL Server.
                        if (open.Count > 0) { Link(open[open.Count - 1], e); open.RemoveAt(open.Count - 1); }
                        if (IsTran(i + 1) && NameAt(i + 2)) last = i + 2;
                        return last;
                    }
                    case TSqlTokenType.Rollback:
                    {
                        int last = IsTran(i + 1) || Word(s, i + 1, "WORK") ? i + 1 : i;
                        var e = Add(i, last, Role.TranEnd);
                        string name = IsTran(i + 1) && NameAt(i + 2) ? Key(s[i + 2]) : null;
                        List<Element> saved;
                        if (name != null && savepoints.TryGetValue(name, out saved))
                            foreach (var save in saved) Link(save, e);
                        else if (name != null && !name.StartsWith("@", StringComparison.Ordinal) && (open.Count == 0 || !string.Equals(open[0].Name, name, StringComparison.Ordinal)))
                        {
                            // SQL Server accepts only the outermost transaction's name (case-sensitive) or a
                            // savepoint: any other name fails with error 6401 and nothing is rolled back.
                        }
                        else
                        {
                            // Without a savepoint, ROLLBACK ends every open transaction.
                            foreach (var begin in open) Link(begin, e);
                            open.Clear();
                        }
                        return name != null ? i + 2 : last;
                    }
                    case TSqlTokenType.Save:
                    {
                        if (!IsTran(i + 1)) return i;
                        var e = Add(i, i + 1, Role.Save);
                        if (NameAt(i + 2))
                        {
                            string name = Key(s[i + 2]); List<Element> list;
                            if (!savepoints.TryGetValue(name, out list)) savepoints[name] = list = new List<Element>();
                            list.Add(e); return i + 2;
                        }
                        return i + 1;
                    }
                    case TSqlTokenType.If:
                    {
                        if (T(i + 1) == TSqlTokenType.Exists && T(i - 2) == TSqlTokenType.Drop) return i;
                        conditions.Add(new Condition { Index = i, Depth = blocks.Count, Paren = parens.Count, Snapshot = open.ToList() });
                        return i;
                    }
                    case TSqlTokenType.Else:
                    {
                        if (blocks.Count > 0 && blocks[blocks.Count - 1].Role == Role.Case) return i;
                        if (conditions.Any(c => c.ElseIndex == i)) return i;
                        var owner = conditions.LastOrDefault(c => c.Started && !c.InElse && c.Depth == blocks.Count && c.Paren == parens.Count);
                        if (owner != null) EnterElse(owner, i);
                        return i;
                    }
                    default:
                        return i;
                }
            }

            int Begin(int i)
            {
                int tran = IsTran(i + 1) ? i + 1 : T(i + 1) == TSqlTokenType.Distributed && IsTran(i + 2) ? i + 2 : -1;
                if (tran > 0)
                {
                    var e = Add(i, tran, Role.TranBegin);
                    if (NameAt(tran + 1)) e.Name = Key(s[tran + 1]);
                    open.Add(e);
                    foreach (var frame in blocks.Where(b => b.Role == Role.Try)) frame.Begun.Add(e);
                    return NameAt(tran + 1) ? tran + 1 : tran;
                }
                if (Word(s, i + 1, "DIALOG", "CONVERSATION")) return i + 1;
                if (Word(s, i + 1, "TRY"))
                {
                    blocks.Add(new Frame { Open = Add(i, i + 1, Role.Try), Role = Role.Try, Snapshot = open.ToList() });
                    return i + 1;
                }
                if (Word(s, i + 1, "CATCH"))
                {
                    var frame = new Frame { Open = Add(i, i + 1, Role.Catch), Role = Role.Catch };
                    if (pendingCatch != null)
                    {
                        // An error can leave open anything begun before or inside TRY.
                        frame.After = pendingCatch.After;
                        open = Merge(pendingCatch.Snapshot, pendingCatch.Begun);
                        pendingCatch = null;
                    }
                    blocks.Add(frame);
                    foreach (var c in conditions.Where(c => c.AwaitCatch)) { c.AwaitCatch = false; c.Block = frame; }
                    return i + 1;
                }
                blocks.Add(new Frame { Open = Add(i, i, Role.Block), Role = Role.Block });
                return i;
            }

            int End(int i)
            {
                if (Word(s, i + 1, "CONVERSATION")) return i + 1;
                Role role = Word(s, i + 1, "TRY") ? Role.Try : Word(s, i + 1, "CATCH") ? Role.Catch : Role.Block;
                int last = role == Role.Block ? i : i + 1;
                var close = Add(i, last, role);
                int found = -1;
                if (role == Role.Block)
                {
                    if (blocks.Count > 0 && (blocks[blocks.Count - 1].Role == Role.Block || blocks[blocks.Count - 1].Role == Role.Case)) found = blocks.Count - 1;
                }
                else found = blocks.FindLastIndex(b => b.Role == role);
                if (found < 0) return last;
                var frame = blocks[found];
                if (frame.Role == Role.Case) close.Role = Role.Case;
                Link(frame.Open, close);
                blocks.RemoveRange(found, blocks.Count - found);
                // IF statements inside the closed block cannot receive a later ELSE.
                conditions.RemoveAll(c => c.Depth > blocks.Count);
                pendingCatch = null;
                if (frame.Role == Role.Try)
                {
                    frame.After = open.ToList();
                    if (T(last + 1) == TSqlTokenType.Begin && Word(s, last + 2, "CATCH")) pendingCatch = frame;
                }
                if (frame.Role == Role.Catch && frame.After != null) open = frame.After.ToList();
                foreach (var c in conditions.Where(c => ReferenceEquals(c.Block, frame)).ToList())
                {
                    if (frame.Role == Role.Try && pendingCatch == frame) { c.AwaitCatch = true; c.Block = null; continue; }
                    Complete(c, last + 1);
                }
                return last;
            }

            void StartBranches(int i)
            {
                for (int n = conditions.Count - 1; n >= 0; n--)
                {
                    var c = conditions[n];
                    if (c.Started || c.Depth != blocks.Count || c.Paren != parens.Count) continue;
                    if (c.InElse ? i != c.ElseIndex + 1 : i <= c.Index || !StatementStart(s, i)) continue;
                    c.Started = true; c.BranchIndex = i;
                    if (!c.InElse) c.Guard = Guard(c.Index + 1, i);
                    var type = T(i);
                    if (type == TSqlTokenType.Begin) c.Branch = IsTran(i + 1) || T(i + 1) == TSqlTokenType.Distributed ? Branch.Tran : Word(s, i + 1, "DIALOG", "CONVERSATION") ? Branch.Opaque : Branch.Block;
                    else if (type == TSqlTokenType.Commit || type == TSqlTokenType.Rollback || type == TSqlTokenType.Save) c.Branch = Branch.Tran;
                    else if (type == TSqlTokenType.If) c.Branch = Branch.If;
                    else c.Branch = Branch.Opaque;
                }
            }

            void AfterStep(int i, int last)
            {
                foreach (var c in conditions.Where(c => c.BranchIndex == i).ToList())
                {
                    if (c.Branch == Branch.Block) c.Block = blocks.Count > 0 ? blocks[blocks.Count - 1] : null;
                    else if (c.Branch == Branch.If) c.Nested = conditions.LastOrDefault(n => n.Index == i);
                    else if (c.Branch == Branch.Tran) Complete(c, last + 1);
                    else if (c.InElse) Complete(c, last + 1); // An ELSE with no transaction statement changes nothing.
                }
            }

            // IF @@TRANCOUNT > 0 (or XACT_STATE() <> 0): when false, nothing is open.
            bool Guard(int from, int to)
            {
                string text = string.Concat(s.Skip(from).Take(to - from).Where(t => t.TokenType != TSqlTokenType.LeftParenthesis && t.TokenType != TSqlTokenType.RightParenthesis).Select(t => t.Text)).ToUpperInvariant();
                return text == "@@TRANCOUNT>0" || text == "@@TRANCOUNT<>0" || text == "@@TRANCOUNT!=0" || text == "@@TRANCOUNT>=1" || text == "XACT_STATE<>0" || text == "XACT_STATE!=0";
            }

            void EnterElse(Condition c, int elseIndex)
            {
                c.ThenState = open.ToList(); open = c.Snapshot.ToList();
                c.InElse = true; c.Started = false; c.ElseIndex = elseIndex; c.BranchIndex = -1; c.Block = null; c.Nested = null;
            }

            void Complete(Condition c, int next)
            {
                if (!conditions.Contains(c)) return;
                if (!c.InElse)
                {
                    if (T(next) == TSqlTokenType.Else && c.Depth == blocks.Count && c.Paren == parens.Count) { EnterElse(c, next); return; }
                    if (!c.Guard) open = Merge(c.Snapshot, open);
                }
                else open = Merge(c.ThenState, open);
                conditions.Remove(c);
                foreach (var parent in conditions.Where(p => ReferenceEquals(p.Nested, c)).ToList()) Complete(parent, next);
            }

            void EndBatch()
            {
                parens.Clear(); blocks.Clear(); conditions.Clear(); pendingCatch = null;
            }

            internal Element At(int caret)
            {
                Element best = null; int rank = 3;
                foreach (var e in elements)
                {
                    int r = e.Start < caret && caret < e.End ? 0 : e.Start == caret ? 1 : e.End == caret ? 2 : 3;
                    if (r < rank) { rank = r; best = e; }
                }
                return best;
            }

            internal void Emit(Element e, HighlightKind kind, List<HighlightSpan> output)
            {
                // Keywords on one line form one mark; a line break splits it.
                int start = s[e.First].Offset;
                for (int k = e.First; k <= e.Last; k++)
                {
                    int end = s[k].Offset + s[k].Text.Length;
                    if (k == e.Last || sql.IndexOf('\n', end, s[k + 1].Offset - end) >= 0)
                    {
                        output.Add(new HighlightSpan(start, end - start, kind));
                        if (k < e.Last) start = s[k + 1].Offset;
                    }
                }
            }
        }
    }
}
