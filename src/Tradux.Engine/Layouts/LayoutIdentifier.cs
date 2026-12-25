using System.Text;
using System.Xml;
using Tradux.Domain.Layouts;

namespace Tradux.Engine.Layouts;

/// <summary>Resultado da identificação da versão de layout de um XML de entrada (ADR-0030).</summary>
public enum LayoutMatchKind
{
    /// <summary>
    /// Todas as condições de ao menos uma variante valeram: só essas são tentadas, na ordem do
    /// template (<see cref="LayoutMatch.Candidates"/>). Várias variantes podem aceitar o mesmo XML
    /// (ex.: duas notas técnicas com o mesmo <c>versao</c>): a sequência do autor decide.
    /// </summary>
    Identified,

    /// <summary>O XML declara valores nos caminhos das condições, mas nenhuma variante os aceita (ex.: chegou 1.05).</summary>
    Unknown,

    /// <summary>Nenhum caminho das condições tem valor no XML: a versão não é identificável.</summary>
    Undeclared,

    /// <summary>
    /// A leitura parou no teto de nós (<see cref="LayoutIdentifier.MaxNodes"/>) antes de achar a
    /// declaração: não se sabe se o XML declara a versão — nunca tratado como "sem declaração".
    /// </summary>
    LimitReached,
}

/// <param name="Candidates">Índices das variantes cujas condições valeram, na ordem do template; vazio quando não identificada.</param>
/// <param name="Observed">Caminho canônico → valor lido (só os que tinham valor).</param>
public sealed record LayoutMatch(LayoutMatchKind Kind, IReadOnlyList<int> Candidates, IReadOnlyDictionary<string, string> Observed)
{
    /// <summary>Primeira variante candidata (ordem do template); -1 quando não identificada.</summary>
    public int VariantIndex => Candidates.Count > 0 ? Candidates[0] : -1;
}

/// <summary>
/// Identifica a variante de layout de um XML pelas condições declaradas pelo autor (ADR-0030).
/// Compilado uma vez por snapshot (as sondas — caminhos distintos de todas as condições — já
/// interpretadas); <see cref="Identify"/> lê o documento em fluxo, sem DTD nem resolução externa,
/// descendo só até a profundidade das sondas e parando assim que todas têm valor. Nada aqui
/// valida o documento: um XML que declara 1.04 com estrutura de 1.01 é identificado como 1.04 e
/// reprovado depois pelo XSD de origem da 1.04 — a declaração não é "corrigida".
/// </summary>
public sealed class LayoutIdentifier
{
    /// <summary>Teto de nós lidos na identificação, além do limite de tamanho da entrada.</summary>
    public const int MaxNodes = 200_000;

    private readonly IReadOnlyList<LayoutDefinition> _variants;
    private readonly IReadOnlyList<(string Key, LayoutPath Path)> _probes;
    private readonly int _maxDepth;
    private readonly HashSet<string> _namespaceProbes;
    private readonly bool _onlyNamespaceProbes;

    /// <summary>Caminhos que alguma condição compara por valor; os demais só precisam de "existe".</summary>
    private readonly HashSet<string> _valueProbes;

    private LayoutIdentifier(IReadOnlyList<LayoutDefinition> variants, IReadOnlyList<(string, LayoutPath)> probes, HashSet<string> valueProbes)
    {
        _variants = variants;
        _probes = probes;
        _valueProbes = valueProbes;
        _maxDepth = probes.Max(p => p.Item2.Steps.Count);
        _namespaceProbes = probes.Where(p => p.Item2.Target == LayoutPathTarget.Namespace).Select(p => p.Item1).ToHashSet(StringComparer.Ordinal);
        _onlyNamespaceProbes = valueProbes.Count > 0 && valueProbes.All(_namespaceProbes.Contains);
    }

    /// <summary>Caminhos canônicos lidos do XML.</summary>
    public IReadOnlyList<string> ProbePaths => _probes.Select(p => p.Key).ToList();

    /// <summary>Compila as condições das variantes (na ordem do template); nulo se nenhuma variante tem condição.</summary>
    /// <exception cref="ArgumentException">Definição inválida (ver <see cref="LayoutDefinition.Problems"/>).</exception>
    public static LayoutIdentifier? Create(IReadOnlyList<LayoutDefinition> variants)
    {
        var probes = new Dictionary<string, LayoutPath>(StringComparer.Ordinal);
        var valueProbes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variant in variants)
        {
            if (variant is null)
            {
                throw new ArgumentException("Versão de layout vazia.");
            }

            if (variant.Problems() is { Count: > 0 } problems)
            {
                throw new ArgumentException($"Versão de layout '{variant.SourceLayout}': {string.Join("; ", problems)}.");
            }

            foreach (var condition in variant.Conditions)
            {
                LayoutPath.TryParse(condition.Path, out var path, out _);
                probes.TryAdd(path.ToString(), path);
                if (condition.Match == LayoutConditionMatch.Value)
                {
                    valueProbes.Add(path.ToString());
                }
            }
        }

        return probes.Count == 0 ? null : new LayoutIdentifier(variants, probes.Select(p => (p.Key, p.Value)).ToList(), valueProbes);
    }

    /// <summary>Caminho canônico de uma condição (a chave de <see cref="LayoutMatch.Observed"/>).</summary>
    public static string Canonical(string path) => LayoutPath.TryParse(path, out var parsed, out _) ? parsed.ToString() : path;

    public LayoutMatch Identify(byte[] xml)
    {
        var (observed, present, limitReached) = Probe(xml);
        var candidates = new List<int>();
        for (var i = 0; i < _variants.Count; i++)
        {
            var conditions = _variants[i].Conditions;
            if (conditions.Count > 0 && conditions.All(c => c.Match == LayoutConditionMatch.Present
                    ? present.Contains(Canonical(c.Path))
                    : observed.TryGetValue(Canonical(c.Path), out var value) && c.Values.Any(v => string.Equals(v.Trim(), value, StringComparison.Ordinal))))
            {
                candidates.Add(i);
            }
        }

        if (candidates.Count > 0)
        {
            return new LayoutMatch(LayoutMatchKind.Identified, candidates, observed);
        }

        // Só namespace lido (o XML quase sempre tem um) não é declaração de versão quando há sondas
        // de outro tipo: XML com namespace e sem @versao continua "sem declaração" (ADR-0030).
        // Tag presente sem valor comparado também não declara versão: sem candidata, é "sem declaração".
        var valued = observed.Keys.Where(_valueProbes.Contains).ToList();
        var declared = _onlyNamespaceProbes ? valued.Count > 0 : valued.Any(k => !_namespaceProbes.Contains(k));
        var kind = declared ? LayoutMatchKind.Unknown : limitReached ? LayoutMatchKind.LimitReached : LayoutMatchKind.Undeclared;
        return new LayoutMatch(kind, [], observed);
    }

    private (Dictionary<string, string> Observed, HashSet<string> Present, bool LimitReached) Probe(byte[] xml)
    {
        var observed = new Dictionary<string, string>(StringComparer.Ordinal);
        var present = new HashSet<string>(StringComparer.Ordinal);
        // Sonda resolvida: com valor (se alguma condição compara valor) ou só presente (se todas são "existe").
        bool Done(string key) => _valueProbes.Contains(key) ? observed.ContainsKey(key) : present.Contains(key);
        var pending = _probes.Count;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = xml.LongLength * 4 + 1024,
        };

        var names = new List<string>();
        // Sondas de texto abertas: profundidade do elemento → (chaves que casam com ele, texto acumulado, simples?).
        var capturing = new Dictionary<int, (List<string> Keys, StringBuilder Text, bool Simple)>();
        var limitReached = false;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml, writable: false), settings);
            var nodes = 0;
            var advance = reader.Read();
            while (advance && pending > 0)
            {
                if (++nodes > MaxNodes)
                {
                    limitReached = true;
                    break;
                }

                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        var depth = reader.Depth;
                        foreach (var open in capturing.Keys.Where(d => d < depth).ToList())
                        {
                            capturing[open] = capturing[open] with { Simple = false }; // tem filho: não é texto simples
                        }

                        if (depth >= _maxDepth)
                        {
                            reader.Skip(); // já posiciona no próximo nó
                            continue;
                        }

                        names.RemoveRange(depth, names.Count - depth);
                        names.Add(reader.LocalName);
                        var empty = reader.IsEmptyElement;
                        foreach (var (key, path) in _probes)
                        {
                            if (Done(key) || path.Steps.Count != depth + 1 || !Matches(path, names))
                            {
                                continue;
                            }

                            switch (path.Target)
                            {
                                case LayoutPathTarget.Namespace:
                                    present.Add(key);
                                    Record(observed, key, reader.NamespaceURI);
                                    break;
                                case LayoutPathTarget.Attribute:
                                    var attribute = Attribute(reader, path.AttributeName!);
                                    if (attribute is not null)
                                    {
                                        present.Add(key); // atributo vazio existe, mas não declara valor
                                    }

                                    Record(observed, key, attribute);
                                    break;
                                case LayoutPathTarget.Text:
                                    present.Add(key); // a tag existe, com qualquer conteúdo (inclusive grupo ou vazia)
                                    if (empty || !_valueProbes.Contains(key))
                                    {
                                        break;
                                    }

                                    // Várias sondas podem casar com o mesmo elemento (/r/v e /*/v): todas recebem o texto.
                                    if (capturing.TryGetValue(depth, out var open))
                                    {
                                        open.Keys.Add(key);
                                    }
                                    else
                                    {
                                        capturing[depth] = ([key], new StringBuilder(), true);
                                    }

                                    break;
                            }

                            if (Done(key))
                            {
                                pending--;
                            }
                        }

                        break;
                    }

                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace:
                        if (capturing.TryGetValue(reader.Depth - 1, out var capture) && capture.Text.Length <= LayoutCondition.MaxValueLength)
                        {
                            capture.Text.Append(reader.Value);
                        }

                        break;

                    case XmlNodeType.EndElement:
                        if (capturing.Remove(reader.Depth, out var closed) && closed.Simple)
                        {
                            foreach (var key in closed.Keys)
                            {
                                Record(observed, key, closed.Text.ToString());
                                if (Done(key))
                                {
                                    pending--;
                                }
                            }
                        }

                        break;
                }

                advance = reader.Read();
            }
        }
        catch (XmlException)
        {
            // XML malformado: fica com o que já foi lido; a validação pelo XSD de origem acusa o problema.
        }

        return (observed, present, limitReached);
    }

    private static bool Matches(LayoutPath path, List<string> names)
    {
        for (var i = 0; i < path.Steps.Count; i++)
        {
            if (!path.StepMatches(i, names[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string? Attribute(XmlReader reader, string localName)
    {
        string? value = null;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.LocalName == localName && reader.NamespaceURI != "http://www.w3.org/2000/xmlns/" && reader.Prefix != "xmlns")
                {
                    value = reader.Value;
                    break;
                }
            }
            while (reader.MoveToNextAttribute());

            reader.MoveToElement();
        }

        return value;
    }

    /// <summary>
    /// Só valor não vazio conta como declarado (atributo vazio = versão não identificável). Valor
    /// mais longo que qualquer valor aceito continua declarado — guardado cortado em
    /// <c>MaxValueLength + 1</c> caracteres, nunca casa e vira "desconhecido", não fallback.
    /// </summary>
    private static void Record(Dictionary<string, string> observed, string key, string? value)
    {
        var trimmed = value?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            observed[key] = trimmed.Length <= LayoutCondition.MaxValueLength ? trimmed : trimmed[..(LayoutCondition.MaxValueLength + 1)];
        }
    }
}
