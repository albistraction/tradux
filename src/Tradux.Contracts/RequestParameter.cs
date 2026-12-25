namespace Tradux.Contracts;

/// <summary>
/// Parâmetro da requisição de conversão, lido pelo operador <c>param</c>: vai no corpo, na lista
/// <c>parametros</c> (<c>[{ "chave": "ChaveSeguranca", "valor": "…" }]</c>), nunca na URL —
/// segredos como a chave do município não ficam em log de proxy nem no histórico.
/// </summary>
/// <param name="Chave">Nome do parâmetro: 1 a 64 caracteres entre letras, dígitos e '_'.</param>
/// <param name="Valor">Valor (texto); vazio é um valor válido.</param>
public sealed record RequestParameter(string? Chave, string? Valor);
