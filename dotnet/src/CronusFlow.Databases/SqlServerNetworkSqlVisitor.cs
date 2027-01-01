using Microsoft.SqlServer.TransactSql.ScriptDom;
using ScriptTableReference = Microsoft.SqlServer.TransactSql.ScriptDom.TableReference;

namespace CronusFlow.Databases;

internal sealed class SqlServerNetworkSqlVisitor : TSqlFragmentVisitor
{
    public HashSet<string> CteNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<(string? Schema, string Name)> Tables { get; } = [];

    public List<string> Functions { get; } = [];

    public string? ViolationCode { get; private set; }

    public override void Visit(TSqlFragment node)
    {
        if (ViolationCode is not null)
        {
            return;
        }

        switch (node)
        {
            case SelectStarExpression:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case NextValueForExpression:
            case GlobalVariableExpression:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case TSqlStatement statement when statement is not SelectStatement:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case SelectStatement select when select.Into is not null:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case TableHint:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case DataModificationTableReference:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case CommonTableExpression cte:
                if (!string.IsNullOrWhiteSpace(cte.ExpressionName?.Value))
                {
                    CteNames.Add(cte.ExpressionName.Value);
                }

                return;
            case NamedTableReference table:
                if (!string.IsNullOrEmpty(table.SchemaObject?.ServerIdentifier?.Value)
                    || !string.IsNullOrEmpty(table.SchemaObject?.DatabaseIdentifier?.Value))
                {
                    Fail(DatabaseErrorCodes.QueryBlocked);
                    return;
                }

                Tables.Add((
                    table.SchemaObject?.SchemaIdentifier?.Value,
                    table.SchemaObject?.BaseIdentifier?.Value ?? string.Empty));
                return;
            case FunctionCall call:
                if (call.CallTarget is not null)
                {
                    Fail(DatabaseErrorCodes.QueryBlocked);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(call.FunctionName?.Value))
                {
                    Functions.Add(call.FunctionName.Value);
                }

                return;
            case CastCall:
                Functions.Add("cast");
                return;
            case CoalesceExpression:
                Functions.Add("coalesce");
                return;
            case NullIfExpression:
                Functions.Add("nullif");
                return;
            case ConvertCall:
            case TryCastCall:
            case TryConvertCall:
            case IIfCall:
            case ParseCall:
            case TryParseCall:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
            case ScriptTableReference tableReference
                when tableReference is not NamedTableReference
                    and not QueryDerivedTable
                    and not QualifiedJoin
                    and not UnqualifiedJoin
                    and not JoinParenthesisTableReference:
                Fail(DatabaseErrorCodes.QueryBlocked);
                return;
        }
    }

    private void Fail(string code)
    {
        ViolationCode ??= code;
    }
}
