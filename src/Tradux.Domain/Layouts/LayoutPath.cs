namespace Tradux.Domain.Layouts;

/// <summary>O que um <see cref="LayoutPath"/> lê do elemento endereçado.</summary>
public enum LayoutPathTarget
{
    /// <summary>Texto do elemento (só elemento simples: o texto direto).</summary>
    Text,

    /// <summary>Valor de um atributo do elemento (nome local, sem prefixo).</summary>
    Attribute,

    /// <summary>URI de namespace do elemento.</summary>
    Namespace,
}

/// <summary>
/// Caminho restrito para identificar a versão de layout (ADR-0030) — deliberadamente fraco, sem
/// XPath: começa na raiz, cada passo é o nome local de um elemento ou <c>*</c> (qualquer
/// elemento), e o último passo opcional diz o que ler:
/// <list type="bullet">
/// <item><c>/DPS/@versao</c> ou <c>/*/@versao</c> — atributo da raiz;</item>
/// <item><c>/*/infDPS/@versao</c> — atributo de um filho;</item>
/// <item><c>/*/infDPS/verAplic</c> — texto de um elemento;</item>
/// <item><c>/*/#namespace</c> — namespace da raiz.</item>
/// </list>
/// Nomes casam pelo nome local, nunca pelo prefixo; vale a primeira ocorrência no documento.
/// </summary>
public sealed record LayoutPath(IReadOnlyList<string> Steps, LayoutPathTarget Target, string? AttributeName)
{
    public const int MaxSteps = 8;
    public const string NamespaceStep = "#namespace";

    /// <summary>Forma canônica (a mesma usada como chave de sonda).</summary>
    public override string ToString() =>
        "/" + string.Join('/', Steps) + Target switch
        {
            LayoutPathTarget.Attribute => "/@" + AttributeName,
            LayoutPathTarget.Namespace => "/" + NamespaceStep,
            _ => "",
        };

    /// <summary>Se o passo <paramref name="depth"/> (0 = raiz) aceita o elemento de nome local <paramref name="localName"/>.</summary>
    public bool StepMatches(int depth, string localName) =>
        depth < Steps.Count && (Steps[depth] == "*" || string.Equals(Steps[depth], localName, StringComparison.Ordinal));

    public static bool TryParse(string? text, out LayoutPath path, out string error)
    {
        path = null!;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 512 || text[0] != '/')
        {
            error = "comece pela raiz, ex.: /*/@versao";
            return false;
        }

        var parts = text[1..].Split('/');
        var steps = new List<string>();
        var target = LayoutPathTarget.Text;
        string? attribute = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var last = i == parts.Length - 1;
            if (part.Length == 0)
            {
                error = "passo vazio (não use // nem / no fim)";
                return false;
            }

            if (part[0] == '@' || part == NamespaceStep)
            {
                if (!last || steps.Count == 0)
                {
                    error = "atributo (@nome) ou #namespace só no último passo, depois de um elemento";
                    return false;
                }

                if (part == NamespaceStep)
                {
                    target = LayoutPathTarget.Namespace;
                }
                else if (IsName(part[1..]))
                {
                    target = LayoutPathTarget.Attribute;
                    attribute = part[1..];
                }
                else
                {
                    error = $"nome de atributo inválido '{part}'";
                    return false;
                }

                continue;
            }

            if (part != "*" && !IsName(part))
            {
                error = $"passo inválido '{part}': use o nome local do elemento (sem prefixo) ou *";
                return false;
            }

            steps.Add(part);
        }

        if (steps.Count is 0 or > MaxSteps)
        {
            error = $"de 1 a {MaxSteps} elementos no caminho";
            return false;
        }

        path = new LayoutPath(steps, target, attribute);
        error = "";
        return true;
    }

    /// <summary>Nome local XML simples (sem prefixo): letra ou _ e depois letras, dígitos, <c>. - _</c>.</summary>
    private static bool IsName(string name) =>
        name.Length is > 0 and <= 128
        && (char.IsLetter(name[0]) || name[0] == '_')
        && name.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_');
}
