using System.Linq.Expressions;
using System.Reflection;
using Tradux.Domain.SourceData;

namespace Tradux.Engine.Operators;

/// <summary>
/// Operadores de contexto da requisição, condições encadeadas, posição em listas, datas em
/// formato livre, documentos e utilidades de texto (ADR-0027). Metadados:
/// <see cref="RuleOperatorMetadata.BuiltIn"/>.
/// </summary>
public sealed partial class RuleOperatorCatalog
{
    private static void RegisterContextOperators(RuleOperatorCatalog catalog)
    {
        RegisterCond(catalog);

        // param(nome[, padrão]): nome literal; lê "$params" da raiz da entrada.
        catalog.Register(new RuleOperatorDefinition("param", 1, 2, (raw, args, context) =>
            Expression.Call(CtxMethod(nameof(ContextOperatorMethods.Param)),
                ScopeOf(context), Expression.Constant(LiteralText(raw[0], "param", "nome do parâmetro")),
                Expression.Constant(args.Count == 2), args.Count == 2 ? args[1] : Expression.Constant(null, typeof(object)))));

        catalog.Register(new RuleOperatorDefinition("now", 0, 1, (_, args, context) =>
            Expression.Call(CtxMethod(nameof(ContextOperatorMethods.Now)),
                ScopeOf(context), args.Count == 1 ? args[0] : Expression.Constant(null, typeof(object)))));

        RegisterCtx(catalog, "parseDate", nameof(ContextOperatorMethods.ParseDate));
        RegisterCtx(catalog, "datePart", nameof(ContextOperatorMethods.DatePart));
        RegisterCtx(catalog, "fail", nameof(ContextOperatorMethods.Fail));
        RegisterCtx(catalog, "wrap", nameof(ContextOperatorMethods.Wrap), optionalTrailing: 1);
        RegisterCtx(catalog, "truncateBytes", nameof(ContextOperatorMethods.TruncateBytes));
        RegisterCtx(catalog, "base64", nameof(ContextOperatorMethods.Base64));
        RegisterCtx(catalog, "mod11", nameof(ContextOperatorMethods.Mod11));
        RegisterCtx(catalog, "isCpf", nameof(ContextOperatorMethods.IsCpf));
        RegisterCtx(catalog, "isCnpj", nameof(ContextOperatorMethods.IsCnpj));

        // formatNumber ganha o separador decimal opcional (layouts com vírgula), sem mudar a cultura invariante.
        RegisterCtx(catalog, "formatNumber", nameof(ContextOperatorMethods.FormatNumberWithSeparator), optionalTrailing: 1);

        static ConstantExpression Rule(OperatorBuildContext context, Domain.Mapping.RuleNode node) =>
            Expression.Constant(context.CompileRule(node), typeof(Func<SourceDataTree, object?>));

        static ConstantExpression NoRule() => Expression.Constant(null, typeof(Func<SourceDataTree, object?>));

        catalog.Register(new RuleOperatorDefinition("itemAt", 3, 3, (raw, args, context) =>
            Expression.Call(CtxMethod(nameof(ContextOperatorMethods.ItemAt)), args[0], args[1], Rule(context, raw[2]), ScopeOf(context))) { DeferredArguments = new HashSet<int> { 2 } });

        catalog.Register(new RuleOperatorDefinition("lastOf", 2, 3, (raw, args, context) =>
            Expression.Call(CtxMethod(nameof(ContextOperatorMethods.LastOf)), args[0], Rule(context, raw[1]),
                raw.Count == 3 ? Rule(context, raw[2]) : NoRule(), ScopeOf(context))) { DeferredArguments = new HashSet<int> { 1, 2 } });

        // topOf(lista, valor do item, chave de ordenação, "asc"|"desc"[, filtro])
        catalog.Register(new RuleOperatorDefinition("topOf", 4, 5, (raw, args, context) =>
        {
            var direction = LiteralText(raw[3], "topOf", "direção (asc ou desc)");
            if (direction is not ("asc" or "desc"))
            {
                throw new NotSupportedException($"'topOf': direção '{direction}' inválida (asc ou desc).");
            }

            return Expression.Call(CtxMethod(nameof(ContextOperatorMethods.TopOf)), args[0], Rule(context, raw[1]), Rule(context, raw[2]),
                Expression.Constant(direction == "desc"), raw.Count == 5 ? Rule(context, raw[4]) : NoRule(), ScopeOf(context));
        }) { DeferredArguments = new HashSet<int> { 1, 2, 4 } });
    }

    /// <summary>
    /// cond(condição1, valor1, condição2, valor2, …[, padrão]): o valor da primeira condição verdadeira;
    /// só ele é calculado. Sem condição verdadeira e sem padrão, é erro (<c>COND_NO_MATCH</c>).
    /// </summary>
    private static void RegisterCond(RuleOperatorCatalog catalog)
    {
        var toBool = typeof(ScalarValues).GetMethod(nameof(ScalarValues.ToBool), BindingFlags.Public | BindingFlags.Static)!;
        var noMatch = typeof(SwitchSupport).GetMethod(nameof(SwitchSupport.CondNoMatch), BindingFlags.Public | BindingFlags.Static)!;

        catalog.Register(new RuleOperatorDefinition("cond", 2, int.MaxValue, (_, args, _) =>
        {
            var hasDefault = args.Count % 2 == 1;
            Expression result = hasDefault ? Expression.Convert(args[^1], typeof(object)) : Expression.Call(noMatch);
            var lastPair = hasDefault ? args.Count - 3 : args.Count - 2;
            for (var i = lastPair; i >= 0; i -= 2)
            {
                result = Expression.Condition(
                    Expression.Call(toBool, args[i]), Expression.Convert(args[i + 1], typeof(object)), Expression.Convert(result, typeof(object)));
            }

            return result;
        }));
    }

    private static Expression ScopeOf(OperatorBuildContext context) =>
        context.Tree ?? throw new InvalidOperationException("Operador de contexto fora da compilação do template.");

    private static MethodInfo CtxMethod(string name) =>
        typeof(ContextOperatorMethods).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Método '{name}' não encontrado em {nameof(ContextOperatorMethods)}.");

    private static void RegisterCtx(RuleOperatorCatalog catalog, string name, string methodName, int optionalTrailing = 0)
    {
        var method = CtxMethod(methodName);
        var arity = method.GetParameters().Length;
        catalog.Register(new RuleOperatorDefinition(name, arity - optionalTrailing, arity, (_, args, _) =>
            Expression.Call(method, Enumerable.Range(0, arity)
                .Select(i => i < args.Count ? args[i] : Expression.Constant(null, typeof(object)))
                .ToArray())));
    }
}
