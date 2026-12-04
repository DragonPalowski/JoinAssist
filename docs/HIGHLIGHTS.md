# Caret highlights

JoinAssist marks two things around the caret in a SQL query tab. Both are on by default and can be switched off independently in **Impostazioni → Evidenziazione**. They only read the text of the tab: nothing is executed and no server is contacted.

## Same name and aliases

Place the caret on a name; no selection is needed. Selecting exactly one whole name also works. Other selections stay with SSMS's own highlighting.

- Tables, columns, CTEs, `#temp` tables and variables with the same name are marked in the whole tab. Case, square brackets and double quotes are ignored. Strings, comments and keywords are never marked.
- On a table **alias** (`o` in `FROM Orders o`), the alias definition gets its own color. Only the `o.column` references and the `UPDATE o` / `DELETE o` target of that same query are marked, including correlated subqueries. A subquery that declares the same alias is excluded. If the query cannot be read yet, plain name matching is used.
- A local `@variable` is marked only up to the next `GO`. `DECLARE`, routine parameters, `CREATE TABLE #t`, `SELECT … INTO #t` and `WITH cte AS` are shown as definitions.
- A single occurrence is not marked.

## Matching pairs

Place the caret next to a parenthesis, or on one of these keywords, to mark its partner:

| Caret on | Partner |
| --- | --- |
| `(` or `)` | the matching parenthesis |
| `BEGIN` / `END` | the block's other end |
| `BEGIN TRY` / `END TRY`, `BEGIN CATCH` / `END CATCH` | the same TRY or CATCH block |
| `CASE` / `END` | the CASE expression's other end |
| `BEGIN TRAN[SACTION]` | every `COMMIT` / `ROLLBACK` that can close it |
| `COMMIT` / `ROLLBACK` | the `BEGIN TRAN` statements it closes |
| `SAVE TRAN name` / `ROLLBACK TRAN name` | the savepoint and the rollbacks to it |

Transactions follow SQL Server's rules:

- With nested transactions, each `COMMIT` closes the innermost open `BEGIN TRAN`.
- `ROLLBACK` without a savepoint name closes all open transactions, so it pairs with all of them.
- `ROLLBACK TRAN name` returns to a `SAVE TRAN name` and leaves the transaction open. With the outermost transaction's name, it closes all open transactions like a plain `ROLLBACK`.
- With an inner or unknown transaction name, SQL Server fails with error 6401 and rolls back nothing. That `ROLLBACK` is marked in red and the transactions stay open. Transaction and savepoint names are case-sensitive.
- Transactions can span `GO`. Parentheses and `BEGIN … END` blocks cannot.

Control flow is considered when it can be read from the text. With `IF … ELSE`, both branches start from the same open transactions. In `BEGIN CATCH`, anything opened before or inside the `TRY` may still be open. So the `BEGIN TRAN` in this script pairs with both the `COMMIT` and the `ROLLBACK`:

```sql
BEGIN TRY
    BEGIN TRAN;
    UPDATE o SET o.Flag = 1 FROM Orders o WHERE o.Id = 1;
    COMMIT TRAN;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRAN;
    THROW;
END CATCH
```

After an `IF` without `ELSE`, a transaction closed in the branch may still be open, so a later `COMMIT` also pairs with it. A guard like `IF @@TRANCOUNT > 0` (or `XACT_STATE() <> 0`) is understood: when the guard is false, nothing is open.

A red mark means the element under the caret has no partner. Examples are a `)` without `(`, an `END` without `BEGIN`, a `COMMIT` with no open transaction, or a `BEGIN TRAN` that is never closed in the tab.

## Limits

This is a static reading of the text. Transactions inside dynamic SQL, called procedures, triggers or `GOTO` jumps are not followed. When the outcome depends on runtime conditions, all possible partners are shown. Tabs over 500,000 characters are not highlighted.

## Colors

Change the colors in **Tools → Options → Environment → Fonts and Colors** (Strumenti → Opzioni → Ambiente → Tipi di carattere e colori). Under **Text Editor**, edit the four entries that start with **JoinAssist -**: occurrences, definition, matching pair and unmatched pair. The item foreground is the border and the item background is the fill. The defaults are semi-transparent so they read on both light and dark themes.
