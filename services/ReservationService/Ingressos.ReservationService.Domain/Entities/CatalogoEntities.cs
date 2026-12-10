namespace Ingressos.ReservationService.Domain.Entities;

public sealed class Local
{
    public string LocalId { get; private set; } = default!;
    public string Nome { get; private set; } = default!;

    private Local() { }

    public Local(string localId, string nome)
    {
        LocalId = localId;
        Nome = nome;
    }
}

public sealed class Evento
{
    public string EventoId { get; private set; } = default!;
    public string Nome { get; private set; } = default!;
    public string LocalId { get; private set; } = default!;
    public DateTimeOffset Data { get; private set; }

    private Evento() { }

    public Evento(string eventoId, string nome, string localId, DateTimeOffset data)
    {
        EventoId = eventoId;
        Nome = nome;
        LocalId = localId;
        Data = data;
    }
}

public sealed class Usuario
{
    public string UsuarioId { get; private set; } = default!;
    public string Nome { get; private set; } = default!;
    public string Email { get; private set; } = default!;

    private Usuario() { }

    public Usuario(string usuarioId, string nome, string email)
    {
        UsuarioId = usuarioId;
        Nome = nome;
        Email = email;
    }
}

public sealed class ConfiguracaoSistema
{
    public int Id { get; private set; } = 1;
    public int TtlReservaSegundos { get; private set; } = 300;
    public int AtrasoPagamentoMs { get; private set; } = 3000;
    public DateTimeOffset AtualizadoEm { get; private set; } = DateTimeOffset.UtcNow;

    private ConfiguracaoSistema() { }

    public ConfiguracaoSistema(int ttlReservaSegundos, int atrasoPagamentoMs)
    {
        Id = 1;
        TtlReservaSegundos = ttlReservaSegundos > 0 ? ttlReservaSegundos : 300;
        AtrasoPagamentoMs = atrasoPagamentoMs >= 0 ? atrasoPagamentoMs : 3000;
        AtualizadoEm = DateTimeOffset.UtcNow;
    }

    public void Atualizar(int ttlReservaSegundos, int atrasoPagamentoMs)
    {
        TtlReservaSegundos = ttlReservaSegundos > 0 ? ttlReservaSegundos : 300;
        AtrasoPagamentoMs = atrasoPagamentoMs >= 0 ? atrasoPagamentoMs : 3000;
        AtualizadoEm = DateTimeOffset.UtcNow;
    }
}
