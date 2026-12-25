using Tradux.Contracts.Design;

namespace Tradux.Application.Assistant;

/// <summary>
/// Campos de origem visíveis num escopo (a raiz, ou o item de uma lista): caminhos com
/// ponto relativos ao escopo, as listas (com o escopo do item) e os objetos (para
/// "objeto único como item"). Usado para recusar propostas com caminhos inventados.
/// </summary>
internal sealed class SourceScope
{
    public Dictionary<string, string> Fields { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, SourceScope> Lists { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, SourceScope> Objects { get; } = new(StringComparer.Ordinal);

    public static SourceScope From(IReadOnlyList<SourceFieldNode>? children)
    {
        var scope = new SourceScope();
        Add(scope, children);
        return scope;
    }

    private static void Add(SourceScope scope, IReadOnlyList<SourceFieldNode>? children)
    {
        foreach (var child in children ?? [])
        {
            scope.Fields[child.Path] = child.Type;
            if (child.Type == "list" && child.Item is { } item)
            {
                scope.Lists[child.Path] = From(item.Children);
            }
            else if (child.Type == "object")
            {
                scope.Objects[child.Path] = ObjectScope(child, child.Path);
                Add(scope, child.Children);
            }
        }
    }

    // Objeto usado como item: os caminhos ficam relativos ao objeto.
    private static SourceScope ObjectScope(SourceFieldNode node, string prefix)
    {
        var scope = new SourceScope();
        foreach (var child in node.Children ?? [])
        {
            var relative = child.Path.StartsWith(prefix + ".", StringComparison.Ordinal) ? child.Path[(prefix.Length + 1)..] : child.Path;
            var copy = child with { Path = relative, Children = Relativize(child.Children, prefix) };
            Add(scope, [copy]);
        }

        return scope;
    }

    private static List<SourceFieldNode>? Relativize(IReadOnlyList<SourceFieldNode>? children, string prefix) =>
        children?.Select(c => c with
        {
            Path = c.Path.StartsWith(prefix + ".", StringComparison.Ordinal) ? c.Path[(prefix.Length + 1)..] : c.Path,
            Children = Relativize(c.Children, prefix),
        }).ToList();

    public bool Has(string path) => Fields.ContainsKey(path);

    /// <summary>Escopo do item de uma lista (ou de um objeto único usado como item) deste escopo.</summary>
    public SourceScope? ItemScope(string path, out bool singleObject)
    {
        singleObject = false;
        if (Lists.TryGetValue(path, out var list))
        {
            return list;
        }

        if (Objects.TryGetValue(path, out var obj))
        {
            singleObject = true;
            return obj;
        }

        return null;
    }
}
