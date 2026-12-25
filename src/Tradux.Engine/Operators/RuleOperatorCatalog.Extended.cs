using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Tradux.Domain.SourceData;

namespace Tradux.Engine.Operators;

/// <summary>
/// Operadores estendidos (ADR-0027): cobrem as regras que antes exigiam conversor C# escrito à
/// mão — contas, máscaras, listas de códigos, escolha entre vários casos, datas e totais de itens.
/// Metadados para o editor: <see cref="RuleOperatorMetadata.BuiltIn"/>.
/// </summary>
public sealed partial class RuleOperatorCatalog
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static void RegisterExtendedOperators(RuleOperatorCatalog catalog)
    {
        RegisterExtVariadic(catalog, "add", nameof(ExtendedOperatorMethods.Add), minArguments: 2);
        RegisterExtVariadic(catalog, "multiply", nameof(ExtendedOperatorMethods.Multiply), minArguments: 2);
        RegisterExt(catalog, "subtract", nameof(ExtendedOperatorMethods.Subtract));
        RegisterExt(catalog, "divide", nameof(ExtendedOperatorMethods.Divide));
        RegisterExt(catalog, "round", nameof(ExtendedOperatorMethods.Round), optionalTrailing: 1);
        RegisterExt(catalog, "abs", nameof(ExtendedOperatorMethods.Abs));
        RegisterExtVariadic(catalog, "min", nameof(ExtendedOperatorMethods.Min), minArguments: 2);
        RegisterExtVariadic(catalog, "max", nameof(ExtendedOperatorMethods.Max), minArguments: 2);

        RegisterExt(catalog, "greaterOrEqual", nameof(ExtendedOperatorMethods.GreaterOrEqual));
        RegisterExt(catalog, "lessOrEqual", nameof(ExtendedOperatorMethods.LessOrEqual));
        RegisterExt(catalog, "between", nameof(ExtendedOperatorMethods.Between));
        RegisterExtVariadic(catalog, "in", nameof(ExtendedOperatorMethods.In), minArguments: 2);
        RegisterExtVariadic(catalog, "notIn", nameof(ExtendedOperatorMethods.NotIn), minArguments: 2);

        RegisterExt(catalog, "upper", nameof(ExtendedOperatorMethods.Upper));
        RegisterExt(catalog, "lower", nameof(ExtendedOperatorMethods.Lower));
        RegisterExt(catalog, "digitsOnly", nameof(ExtendedOperatorMethods.DigitsOnly));
        RegisterExt(catalog, "removeAccents", nameof(ExtendedOperatorMethods.RemoveAccents));
        RegisterExt(catalog, "blankToNull", nameof(ExtendedOperatorMethods.BlankToNull));
        RegisterExt(catalog, "length", nameof(ExtendedOperatorMethods.Length));
        RegisterExt(catalog, "contains", nameof(ExtendedOperatorMethods.Contains));
        RegisterExt(catalog, "startsWith", nameof(ExtendedOperatorMethods.StartsWith));
        RegisterExt(catalog, "endsWith", nameof(ExtendedOperatorMethods.EndsWith));
        RegisterExt(catalog, "right", nameof(ExtendedOperatorMethods.Right));
        RegisterExt(catalog, "split", nameof(ExtendedOperatorMethods.Split));
        RegisterRegex(catalog);

        RegisterSwitch(catalog);

        RegisterExt(catalog, "addDays", nameof(ExtendedOperatorMethods.AddDays));
        RegisterExt(catalog, "addMonths", nameof(ExtendedOperatorMethods.AddMonths));
        RegisterExt(catalog, "daysBetween", nameof(ExtendedOperatorMethods.DaysBetween));
        RegisterExt(catalog, "toTimeZone", nameof(ExtendedOperatorMethods.ToTimeZone));

        RegisterAggregates(catalog);
    }

    private static MethodInfo ExtMethod(string name) =>
        typeof(ExtendedOperatorMethods).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Método '{name}' não encontrado em {nameof(ExtendedOperatorMethods)}.");

    /// <summary>Aridade fixa pelo método; os últimos <paramref name="optionalTrailing"/> parâmetros podem faltar (nulo).</summary>
    private static void RegisterExt(RuleOperatorCatalog catalog, string name, string methodName, int optionalTrailing = 0)
    {
        var method = ExtMethod(methodName);
        var arity = method.GetParameters().Length;
        catalog.Register(new RuleOperatorDefinition(name, arity - optionalTrailing, arity, (_, args, _) =>
            Expression.Call(method, Enumerable.Range(0, arity)
                .Select(i => i < args.Count ? args[i] : Expression.Constant(null, typeof(object)))
                .ToArray())));
    }

    private static void RegisterExtVariadic(RuleOperatorCatalog catalog, string name, string methodName, int minArguments)
    {
        var method = ExtMethod(methodName);
        catalog.Register(new RuleOperatorDefinition(name, minArguments, int.MaxValue, (_, args, _) =>
            Expression.Call(method, Expression.NewArrayInit(typeof(object), args))));
    }

    private static void RegisterRegex(RuleOperatorCatalog catalog)
    {
        // Padrão sempre literal, compilado uma vez na compilação do template; sem retrocesso
        // (NonBacktracking) e com timeout — regex do autor nunca trava a geração.
        static ConstantExpression Pattern(Domain.Mapping.RuleNode node, string operatorName)
        {
            var pattern = LiteralText(node, operatorName, "expressão regular");
            try
            {
                return Expression.Constant(new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, RegexTimeout));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                throw new NotSupportedException($"'{operatorName}': expressão regular inválida ou não suportada ('{pattern}'): {ex.Message}");
            }
        }

        catalog.Register(new RuleOperatorDefinition("matches", 2, 2, (raw, args, _) =>
            Expression.Call(ExtMethod(nameof(ExtendedOperatorMethods.Matches)), args[0], Pattern(raw[1], "matches"))));
        catalog.Register(new RuleOperatorDefinition("regexReplace", 3, 3, (raw, args, _) =>
            Expression.Call(ExtMethod(nameof(ExtendedOperatorMethods.RegexReplace)), args[0], Pattern(raw[1], "regexReplace"), args[2])));
    }

    /// <summary>
    /// switch(valor, caso1, resultado1, caso2, resultado2, …[, padrão]): o resultado do primeiro caso
    /// igual ao valor (mesma igualdade de <c>equals</c>). Só o resultado escolhido é calculado. Sem caso
    /// igual e sem padrão, é erro (<c>SWITCH_NO_MATCH</c>) — um código novo nunca vira vazio em silêncio.
    /// </summary>
    private static void RegisterSwitch(RuleOperatorCatalog catalog)
    {
        var areEqual = Method(nameof(RuleOperatorMethods.AreEqual));
        var toBool = typeof(ScalarValues).GetMethod(nameof(ScalarValues.ToBool), BindingFlags.Public | BindingFlags.Static)!;
        var noMatch = ExtMethodOf(nameof(SwitchSupport.NoMatch));

        catalog.Register(new RuleOperatorDefinition("switch", 3, int.MaxValue, (_, args, _) =>
        {
            var value = Expression.Variable(typeof(object), "switchValue");
            var hasDefault = args.Count % 2 == 0;
            Expression result = hasDefault ? args[^1] : Expression.Call(noMatch, value);
            var lastCase = hasDefault ? args.Count - 3 : args.Count - 2;
            for (var i = lastCase; i >= 1; i -= 2)
            {
                var test = Expression.Call(toBool, Expression.Call(areEqual, value, args[i]));
                result = Expression.Condition(test, Expression.Convert(args[i + 1], typeof(object)), Expression.Convert(result, typeof(object)));
            }

            return Expression.Block(typeof(object), [value], Expression.Assign(value, args[0]), result);
        }));
    }

    private static MethodInfo ExtMethodOf(string name) =>
        typeof(SwitchSupport).GetMethod(name, BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// Agregação sobre listas: o 1º argumento é a lista; a sub-regra (e o filtro) é avaliada em cada
    /// item, com os campos do item no escopo atual e a raiz da entrada no escopo raiz — igual ao
    /// bloco "for each".
    /// </summary>
    private static void RegisterAggregates(RuleOperatorCatalog catalog)
    {
        static Expression Scope(OperatorBuildContext context) =>
            context.Tree ?? throw new InvalidOperationException("Agregação fora da compilação do template.");

        static ConstantExpression Rule(OperatorBuildContext context, Domain.Mapping.RuleNode node) =>
            Expression.Constant(context.CompileRule(node), typeof(Func<SourceDataTree, object?>));

        static ConstantExpression NoRule() => Expression.Constant(null, typeof(Func<SourceDataTree, object?>));

        void Aggregate(string name, string methodName) =>
            catalog.Register(new RuleOperatorDefinition(name, 2, 2, (raw, args, context) =>
                Expression.Call(ExtMethod(methodName), args[0], Rule(context, raw[1]), Scope(context))) { DeferredArguments = new HashSet<int> { 1 } });

        Aggregate("sum", nameof(ExtendedOperatorMethods.Sum));
        Aggregate("any", nameof(ExtendedOperatorMethods.Any));
        Aggregate("all", nameof(ExtendedOperatorMethods.All));
        Aggregate("minOf", nameof(ExtendedOperatorMethods.MinOf));
        Aggregate("maxOf", nameof(ExtendedOperatorMethods.MaxOf));

        catalog.Register(new RuleOperatorDefinition("count", 1, 2, (raw, args, context) =>
            Expression.Call(ExtMethod(nameof(ExtendedOperatorMethods.Count)), args[0],
                raw.Count == 2 ? Rule(context, raw[1]) : NoRule(), Scope(context))) { DeferredArguments = new HashSet<int> { 1 } });

        catalog.Register(new RuleOperatorDefinition("firstOf", 2, 3, (raw, args, context) =>
            Expression.Call(ExtMethod(nameof(ExtendedOperatorMethods.FirstOf)), args[0], Rule(context, raw[1]),
                raw.Count == 3 ? Rule(context, raw[2]) : NoRule(), Scope(context))) { DeferredArguments = new HashSet<int> { 1, 2 } });

        catalog.Register(new RuleOperatorDefinition("joinItems", 2, 3, (raw, args, context) =>
            Expression.Call(ExtMethod(nameof(ExtendedOperatorMethods.JoinItems)), args[0], Rule(context, raw[1]),
                args.Count == 3 ? args[2] : Expression.Constant(null, typeof(object)), Scope(context))) { DeferredArguments = new HashSet<int> { 1 } });
    }
}

/// <summary>Apoio do <c>switch</c>.</summary>
public static class SwitchSupport
{
    public static object? CondNoMatch() =>
        throw new RuleOperatorException("COND_NO_MATCH", "Nenhuma condição do 'cond' é verdadeira e não há padrão.");

    public static object? NoMatch(object? value) =>
        throw new RuleOperatorException(
            "SWITCH_NO_MATCH",
            $"Nenhum caso do 'switch' corresponde ao valor '{(ScalarValues.TryToText(value, out var text) ? text : ScalarValues.DescribeKind(value))}' e não há padrão.");
}
