namespace Tradux.Application;

/// <summary>
/// Pedido recusado com um código estável (catálogo em <c>docs/api/ERROR_CODES.md</c>): a API
/// devolve o código no <c>ProblemDetails</c> (<c>code</c>) e o editor o mostra junto da mensagem.
/// Continua sendo <see cref="ArgumentException"/>: quem já trata pedido inválido não muda.
/// </summary>
public class CodedArgumentException(string code, string message, string? paramName = null) : ArgumentException(message, paramName)
{
    public string Code { get; } = code;
}
