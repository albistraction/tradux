using System.Globalization;
using System.Text.Json;
using Tradux.Domain.SourceData;

namespace Tradux.Application.Generation;

/// <summary>
/// Contexto da requisição de geração, lido pelos operadores <c>param(nome[, padrão])</c> e
/// <c>now([deslocamento])</c>: os parâmetros enviados por quem chama e o instante da geração.
/// Vai na raiz da árvore de origem nas chaves reservadas <see cref="ParamsKey"/> e
/// <see cref="NowKey"/> — sempre vindas da requisição: chaves com esses nomes na entrada (XML ou
/// JSON) são descartadas, nunca sobrescrevem o contexto.
/// </summary>
public sealed record RequestContext(IReadOnlyDictionary<string, string> Parameters, DateTimeOffset Now)
{
    public const string ParamsKey = "$params";
    public const string NowKey = "$now";

    public static RequestContext Of(IReadOnlyDictionary<string, string>? parameters, DateTimeOffset now) =>
        new(parameters ?? new Dictionary<string, string>(StringComparer.Ordinal), now);

    /// <summary>O instante em ISO-8601 UTC com segundos (ex.: <c>2026-11-26T13:05:00Z</c>), invariant culture.</summary>
    public string NowText => Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Valores da raiz com o contexto (entrada sem as chaves reservadas).</summary>
    public IReadOnlyDictionary<string, object?> Apply(IReadOnlyDictionary<string, object?> values)
    {
        var withContext = new Dictionary<string, object?>(values.Count + 2, StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (!IsReserved(key))
            {
                withContext[key] = value;
            }
        }

        withContext[ParamsKey] = Parameters.ToDictionary(p => p.Key, p => (object?)p.Value, StringComparer.Ordinal) as IReadOnlyDictionary<string, object?>;
        withContext[NowKey] = NowText;
        return withContext;
    }

    /// <summary>Árvore montada de um objeto JSON com o contexto na raiz.</summary>
    public SourceDataTree Apply(SourceDataTree tree, JsonElement json)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (json.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in json.EnumerateObject())
            {
                // Chave exata primeiro (TryGetValue só navega por ponto quando ela não existe).
                if (!IsReserved(property.Name) && tree.TryGetValue(property.Name, out var value))
                {
                    values[property.Name] = value;
                }
            }
        }

        return new SourceDataTree(Apply(values));
    }

    public static bool IsReserved(string key) => key is ParamsKey or NowKey;
}

/// <summary>
/// Validação dos parâmetros da requisição (nomes <c>[A-Za-z0-9_]{1,64}</c>, quantidade e tamanho por
/// <see cref="GenerationLimits"/>) e conferência dos obrigatórios. Toda recusa tem código estável.
/// </summary>
public static class RequestParameters
{
    public const string NameInvalidCode = "PARAMETER_NAME_INVALID";
    public const string DuplicatedCode = "PARAMETER_DUPLICATED";
    public const string ValueMissingCode = "PARAMETER_VALUE_MISSING";
    public const string TooLongCode = "PARAMETER_TOO_LONG";
    public const string TooManyCode = "PARAMETERS_TOO_MANY";

    /// <summary>Parâmetro sem padrão (marcado obrigatório no editor) que a requisição não trouxe.</summary>
    public const string RequiredMissingCode = "REQUIRED_PARAMETER_MISSING";

    /// <summary>
    /// Lista <c>parametros</c> do corpo (<c>[{ chave, valor }]</c>) como dicionário; nula ou vazia = sem parâmetros.
    /// </summary>
    /// <exception cref="CodedArgumentException">Chave ausente/inválida, repetida ou sem valor (a mensagem nunca traz o valor).</exception>
    public static IReadOnlyDictionary<string, string>? FromList(IReadOnlyList<Contracts.RequestParameter?>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
        {
            var position = (i + 1).ToString(CultureInfo.InvariantCulture);
            if (parameters[i] is not { } parameter || !IsValidName(parameter.Chave))
            {
                throw new CodedArgumentException(NameInvalidCode,
                    $"parametros[{position}]: \"chave\" precisa ter de 1 a 64 caracteres entre letras, dígitos e '_'.", nameof(parameters));
            }

            if (parameter.Valor is null)
            {
                throw new CodedArgumentException(ValueMissingCode, $"Parâmetro '{parameter.Chave}' sem \"valor\" (use \"\" para valor vazio).", nameof(parameters));
            }

            if (!result.TryAdd(parameter.Chave!, parameter.Valor))
            {
                throw new CodedArgumentException(DuplicatedCode, $"Parâmetro '{parameter.Chave}' informado mais de uma vez em \"parametros\".", nameof(parameters));
            }
        }

        return result;
    }

    /// <exception cref="CodedArgumentException">Nome inválido, parâmetros demais ou valor longo demais (a mensagem nunca traz o valor).</exception>
    public static IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string>? parameters, GenerationLimits limits)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        if (parameters.Count > limits.MaxParameters)
        {
            throw new CodedArgumentException(TooManyCode, $"Mais de {limits.MaxParameters.ToString(CultureInfo.InvariantCulture)} parâmetros na requisição.", nameof(parameters));
        }

        foreach (var (name, value) in parameters)
        {
            if (!IsValidName(name))
            {
                throw new CodedArgumentException(NameInvalidCode, "Nome de parâmetro: 1 a 64 caracteres entre letras, dígitos e '_'.", nameof(parameters));
            }

            if (value is null)
            {
                throw new CodedArgumentException(ValueMissingCode, $"Parâmetro '{name}' sem valor.", nameof(parameters));
            }

            if (value.Length > limits.MaxParameterLength)
            {
                throw new CodedArgumentException(TooLongCode,
                    $"Parâmetro '{name}' com mais de {limits.MaxParameterLength.ToString(CultureInfo.InvariantCulture)} caracteres.", nameof(parameters));
            }
        }

        return parameters;
    }

    /// <summary>
    /// Um diagnóstico crítico por parâmetro obrigatório ausente (em ordem alfabética), dizendo
    /// exatamente o que enviar; vazio se a requisição traz todos.
    /// </summary>
    public static IReadOnlyList<Contracts.Diagnostic> Missing(IReadOnlyList<string> required, IReadOnlyDictionary<string, string> parameters) =>
        required.Where(name => !parameters.ContainsKey(name))
            .Select(name => Contracts.Diagnostic.Critical(RequiredMissingCode,
                $"Parâmetro obrigatório '{name}' não foi enviado: a conversão foi recusada.",
                $"Envie no corpo da requisição: \"parametros\": [{{ \"chave\": \"{name}\", \"valor\": \"…\" }}]."))
            .ToList();

    public static bool IsValidName(string? name) =>
        name is { Length: >= 1 and <= 64 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
