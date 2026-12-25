using Tradux.Domain.Layouts;

namespace Tradux.Application.Snapshots;

/// <summary>
/// Regras de forma das versões de layout de um conteúdo (ADR-0030), conferidas na publicação
/// (reprova) e no cache-miss (snapshot gravado fora delas não compila):
/// <list type="bullet">
/// <item>alternativas exigem versão de layout em todas as variantes, com rótulos únicos;</item>
/// <item>com mais de uma variante, toda variante precisa de condições. Duas variantes podem aceitar
/// o mesmo XML (ex.: notas técnicas com o mesmo <c>versao</c>): a ordem do template decide;</item>
/// <item>alternativa não tem alternativas próprias nem "exigir identificação";</item>
/// <item>"exigir identificação" pede condições.</item>
/// </list>
/// </summary>
public static class LayoutRules
{
    public const int MaxLayouts = 8;
    public const string InvalidCode = "LAYOUT_CONFIGURATION_INVALID";

    public static IReadOnlyList<string> Problems(SnapshotContent content)
    {
        var problems = new List<string>();
        var alternates = content.AlternateLayouts ?? [];
        if (content.Layout is null)
        {
            if (alternates.Count > 0)
            {
                problems.Add("informe a versão de layout da variante principal para ter outras versões");
            }

            if (content.RequireLayoutIdentification)
            {
                problems.Add("'exigir identificação' precisa de versão de layout com condições");
            }

            return problems;
        }

        if (alternates.Count + 1 > MaxLayouts)
        {
            problems.Add($"no máximo {MaxLayouts} versões de layout por template");
        }

        var variants = content.LayoutVariants();
        foreach (var alternate in alternates)
        {
            if (alternate is null)
            {
                problems.Add("versão de layout vazia");
                return problems;
            }

            if (alternate.AlternateLayouts is { Count: > 0 } || alternate.RequireLayoutIdentification)
            {
                problems.Add($"versão de layout '{alternate.Layout?.SourceLayout}': só a principal declara outras versões e 'exigir identificação'");
            }
        }

        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variant in variants)
        {
            if (variant.Layout is not { } layout)
            {
                problems.Add("toda versão de layout precisa de rótulo de origem");
                continue;
            }

            foreach (var problem in layout.Problems())
            {
                problems.Add($"versão de layout '{layout.SourceLayout}': {problem}");
            }

            if (!labels.Add(layout.SourceLayout))
            {
                problems.Add($"versão de layout de origem '{layout.SourceLayout}' repetida");
            }

            var conditions = layout.Conditions ?? [];
            if (conditions.Count == 0)
            {
                if (variants.Count > 1)
                {
                    problems.Add($"versão de layout '{layout.SourceLayout}': informe as condições que a identificam no XML (com várias versões, toda versão precisa delas)");
                }
            }
        }

        if (content.RequireLayoutIdentification && (content.Layout.Conditions ?? []).Count == 0)
        {
            problems.Add("'exigir identificação' precisa de condições de identificação");
        }

        return problems;
    }

    /// <summary>Rótulo da versão de layout de cada variante, na ordem; vazio sem versões de layout.</summary>
    public static IReadOnlyList<string> Labels(SnapshotContent content) =>
        content.Layout is null ? [] : content.LayoutVariants().Select(v => v.Layout?.SourceLayout ?? "").ToList();
}
