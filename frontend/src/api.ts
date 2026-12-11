export type SeatStatus = 'disponivel' | 'reservado' | 'vendido';
export type PaymentSimulation = 'aprovar' | 'recusar' | 'atrasar';
export type PaymentMethod = 'pix' | 'cartao';

export interface UserSession {
  usuarioId: string;
  nome: string;
  username: string;
  avatarColor: string;
}

export interface SeatItem {
  assento_id: string;
  status: SeatStatus;
}

export interface ListSeatsResponse {
  evento_id: string;
  setor: string | null;
  assentos: SeatItem[];
}

export interface ReservationResponse {
  reserva_id: string;
  status: 'reservada' | 'confirmada' | 'recusada' | 'cancelada' | 'expirada';
  valor_total: number;
  expira_em: string;
}

export interface PaymentResponse {
  reserva_id: string;
  status: string;
  valor_cobrado?: number;
}

const API_BASE = (import.meta.env.VITE_API_URL as string | undefined)?.replace(/\/$/, '') || '/api';

export async function listarAssentos(eventoId: string, setor: string): Promise<ListSeatsResponse> {
  const res = await fetch(
    `${API_BASE}/eventos/${encodeURIComponent(eventoId)}/assentos?setor=${encodeURIComponent(setor)}`
  );
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  return res.json();
}

export async function reservarAssentos(
  eventoId: string,
  usuarioId: string,
  assentoIds: string[],
  idempotencyKey: string
): Promise<{ status: number; data: ReservationResponse | { erro: string }; elapsedMs: number }> {
  const start = performance.now();
  const res = await fetch(`${API_BASE}/reservas`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'Idempotency-Key': idempotencyKey,
    },
    body: JSON.stringify({
      evento_id: eventoId,
      usuario_id: usuarioId,
      assento_ids: assentoIds,
    }),
  });
  const data = await res.json().catch(() => ({ erro: `HTTP ${res.status}` }));
  return { status: res.status, data, elapsedMs: Math.round(performance.now() - start) };
}

export async function pagarReserva(
  reservaId: string,
  simulacao: PaymentSimulation,
  idempotencyKey: string,
  metodo: PaymentMethod = 'pix'
): Promise<{ status: number; data: PaymentResponse | { erro: string }; elapsedMs: number }> {
  const start = performance.now();
  const res = await fetch(`${API_BASE}/reservas/${encodeURIComponent(reservaId)}/pagamento`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      'Idempotency-Key': idempotencyKey,
    },
    body: JSON.stringify({ metodo, simulacao }),
  });
  const data = await res.json().catch(() => ({ erro: `HTTP ${res.status}` }));
  return { status: res.status, data, elapsedMs: Math.round(performance.now() - start) };
}

export async function consultarReserva(reservaId: string): Promise<ReservationResponse> {
  const res = await fetch(`${API_BASE}/reservas/${encodeURIComponent(reservaId)}`);
  if (!res.ok) throw new Error(`HTTP ${res.status}`);
  return res.json();
}

export async function carregarDemoEventos(): Promise<void> {
  const makeSeats = (prefix: string, filas: number, porFila: number) => {
    const out: string[] = [];
    for (let f = 1; f <= filas; f++) {
      for (let n = 1; n <= porFila; n++) {
        out.push(`${prefix}-${String(f).padStart(2, '0')}-${String(n).padStart(3, '0')}`);
      }
    }
    return out;
  };

  const payload = {
    config: { ttl_reserva_segundos: 45, atraso_pagamento_ms: 3000 },
    locais: [
      {
        local_id: 'VIP',
        nome: 'Sala VIP Exclusiva',
        setores: [{ setor: 'SALA', preco: 100000, assentos: makeSeats('VIP-SALA', 5, 10) }],
      },
      {
        local_id: 'CLUBE',
        nome: 'Clube da Esquina',
        setores: [{ setor: 'PISTA', preco: 8000, assentos: makeSeats('CLUBE-PISTA', 6, 10) }],
      },
      {
        local_id: 'TEATRO',
        nome: 'Teatro Municipal',
        setores: [
          { setor: 'PLATEIA', preco: 20000, assentos: makeSeats('TEATRO-PLATEIA', 6, 10) },
          { setor: 'CAMAROTE', preco: 35000, assentos: makeSeats('TEATRO-CAMAROTE', 4, 10) },
          { setor: 'BALCAO', preco: 12000, assentos: makeSeats('TEATRO-BALCAO', 5, 10) },
        ],
      },
      {
        local_id: 'ARENA',
        nome: 'Arena Multiuso',
        setores: [
          { setor: 'A', preco: 45000, assentos: makeSeats('ARENA-A', 6, 10) },
          { setor: 'C', preco: 30000, assentos: makeSeats('ARENA-C', 6, 10) },
        ],
      },
    ],
    eventos: [
      { evento_id: 'E4', nome: 'Encontro com a Banda (VIP)', local_id: 'VIP', data: '2026-12-15T20:00:00-03:00' },
      { evento_id: 'E1', nome: 'Festival de Verão 2026', local_id: 'ARENA', data: '2026-12-12T20:00:00-03:00' },
      { evento_id: 'E2', nome: 'Orquestra Sinfônica', local_id: 'TEATRO', data: '2026-12-13T19:00:00-03:00' },
      { evento_id: 'E3', nome: 'Noite de Stand-up', local_id: 'CLUBE', data: '2026-12-14T21:00:00-03:00' },
      { evento_id: 'E5', nome: 'Peça de Teatro — Estreia', local_id: 'TEATRO', data: '2026-12-16T20:00:00-03:00' },
    ],
    usuarios: [
      { usuario_id: 'U000001', nome: 'Flávio Filho', email: 'flavio@ingressos.com' },
      { usuario_id: 'U000002', nome: 'John Victor', email: 'john@ingressos.com' },
      { usuario_id: 'U000003', nome: 'Ana Silva', email: 'ana@ingressos.com' },
    ],
  };

  const res = await fetch(`${API_BASE}/_teste/carga`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Chave-Teste': 'kit-avaliacao' },
    body: JSON.stringify(payload),
  });
  if (!res.ok) throw new Error(`Falha ao carregar eventos: HTTP ${res.status}`);
}
