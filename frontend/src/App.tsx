import { FormEvent, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  carregarDemoEventos,
  consultarReserva,
  listarAssentos,
  pagarReserva,
  reservarAssentos,
  type PaymentMethod,
  type PaymentSimulation,
  type ReservationResponse,
  type SeatItem,
  type UserSession,
} from './api';

interface SectorDef {
  id: string;
  label: string;
  precoCentavos: number;
}

interface EventDef {
  id: string;
  title: string;
  category: string;
  venue: string;
  dateLabel: string;
  accent: string;
  sectors: SectorDef[];
}

interface LogEntry {
  id: string;
  time: string;
  action: string;
  detail: string;
  tone: 'ok' | 'warn' | 'err' | 'info';
}

interface ToastMsg {
  id: string;
  text: string;
  tone: 'ok' | 'warn' | 'err';
}

interface TicketVoucher {
  reservaId: string;
  eventoTitle: string;
  venue: string;
  dateLabel: string;
  setor: string;
  assentos: string[];
  titular: string;
  valorCentavos: number;
  metodo: PaymentMethod;
  emitidoEm: string;
}

const EVENTS: EventDef[] = [
  {
    id: 'E4',
    title: 'Encontro com a Banda — Sessão VIP',
    category: 'SHOW EXCLUSIVO',
    venue: 'Sala VIP · João Pessoa',
    dateLabel: '15 Dez 2026 · 20:00',
    accent: 'linear-gradient(135deg, #4f46e5 0%, #9333ea 55%, #db2777 100%)',
    sectors: [{ id: 'SALA', label: 'Sala VIP', precoCentavos: 100000 }],
  },
  {
    id: 'E1',
    title: 'Festival de Verão 2026',
    category: 'FESTIVAL',
    venue: 'Arena Multiuso · João Pessoa',
    dateLabel: '12 Dez 2026 · 20:00',
    accent: 'linear-gradient(135deg, #ea580c 0%, #dc2626 55%, #be185d 100%)',
    sectors: [
      { id: 'A', label: 'Setor A (Frente Palco)', precoCentavos: 45000 },
      { id: 'C', label: 'Setor C (Arquibancada)', precoCentavos: 30000 },
    ],
  },
  {
    id: 'E2',
    title: 'Orquestra Sinfônica — Gala',
    category: 'MÚSICA CLÁSSICA',
    venue: 'Teatro Municipal',
    dateLabel: '13 Dez 2026 · 19:00',
    accent: 'linear-gradient(135deg, #0284c7 0%, #2563eb 60%, #4338ca 100%)',
    sectors: [
      { id: 'PLATEIA', label: 'Plateia Central', precoCentavos: 20000 },
      { id: 'CAMAROTE', label: 'Camarote', precoCentavos: 35000 },
      { id: 'BALCAO', label: 'Balcão Superior', precoCentavos: 12000 },
    ],
  },
  {
    id: 'E3',
    title: 'Noite de Stand-up Comedy',
    category: 'COMÉDIA',
    venue: 'Clube da Esquina',
    dateLabel: '14 Dez 2026 · 21:00',
    accent: 'linear-gradient(135deg, #059669 0%, #0d9488 55%, #0284c7 100%)',
    sectors: [{ id: 'PISTA', label: 'Pista Mesas', precoCentavos: 8000 }],
  },
  {
    id: 'E5',
    title: 'Peça de Teatro — Grande Estreia',
    category: 'TEATRO',
    venue: 'Teatro Municipal',
    dateLabel: '16 Dez 2026 · 20:00',
    accent: 'linear-gradient(135deg, #d97706 0%, #ea580c 55%, #b91c1c 100%)',
    sectors: [
      { id: 'PLATEIA', label: 'Plateia', precoCentavos: 20000 },
      { id: 'BALCAO', label: 'Balcão', precoCentavos: 12000 },
      { id: 'CAMAROTE', label: 'Camarote', precoCentavos: 35000 },
    ],
  },
];

const SESSION_KEY = 'ingressos_live_session_v2';
const AVATAR_COLORS = ['#6366f1', '#ec4899', '#10b981', '#f59e0b', '#06b6d4', '#8b5cf6'];

function formatBRL(centavos: number): string {
  return (centavos / 100).toLocaleString('pt-BR', { style: 'currency', currency: 'BRL' });
}

function newIdemKey(prefix: string): string {
  return `${prefix}-${crypto.randomUUID().slice(0, 8)}`;
}

function buildUserFromUsername(rawUsername: string): UserSession {
  const clean = rawUsername.trim().toLowerCase();
  if (clean === 'flavio' || clean === 'flavio@ingressos.com') {
    return { usuarioId: 'U000001', nome: 'Flávio Filho', username: 'flavio', avatarColor: '#6366f1' };
  }
  if (clean === 'john' || clean === 'john@ingressos.com') {
    return { usuarioId: 'U000002', nome: 'John Victor', username: 'john', avatarColor: '#ec4899' };
  }
  let hash = 0;
  for (let i = 0; i < clean.length; i++) hash = (hash * 31 + clean.charCodeAt(i)) % 90000;
  const idNum = String(hash + 1000).padStart(6, '0');
  const displayName = rawUsername
    .trim()
    .split(/[\s@._-]+/)
    .filter(Boolean)
    .map((p) => p[0].toUpperCase() + p.slice(1))
    .join(' ');
  return {
    usuarioId: `U${idNum}`,
    nome: displayName || 'Visitante',
    username: clean || 'visitante',
    avatarColor: AVATAR_COLORS[hash % AVATAR_COLORS.length],
  };
}

function loadSession(): UserSession | null {
  try {
    const raw = sessionStorage.getItem(SESSION_KEY);
    return raw ? (JSON.parse(raw) as UserSession) : null;
  } catch {
    return null;
  }
}

/** Gera um QR visual determinístico em SVG a partir do reservaId */
function TicketQr({ code }: { code: string }) {
  const cells: { x: number; y: number }[] = [];
  let seed = 0;
  for (let i = 0; i < code.length; i++) seed = (seed * 33 + code.charCodeAt(i)) >>> 0;

  for (let y = 0; y < 9; y++) {
    for (let x = 0; x < 9; x++) {
      const isCorner = (x < 3 && y < 3) || (x > 5 && y < 3) || (x < 3 && y > 5);
      const bit = ((seed >> ((x + y * 9) % 24)) ^ (x * 7 + y * 13)) & 1;
      if (isCorner || bit === 1) cells.push({ x, y });
    }
  }

  return (
    <svg viewBox="0 0 9 9" className="qr-svg" aria-label="QR Code do Ingresso">
      <rect width="9" height="9" fill="#ffffff" rx="0.6" />
      {cells.map((c, idx) => (
        <rect key={idx} x={c.x + 0.12} y={c.y + 0.12} width="0.76" height="0.76" fill="#0f172a" rx="0.1" />
      ))}
    </svg>
  );
}

export default function App() {
  const [user, setUser] = useState<UserSession | null>(() => loadSession());
  const [loginUsername, setLoginUsername] = useState('');
  const [loginPassword, setLoginPassword] = useState('');
  const [loginError, setLoginError] = useState<string | null>(null);

  const [selectedEvent, setSelectedEvent] = useState<EventDef>(EVENTS[0]);
  const [selectedSector, setSelectedSector] = useState<SectorDef>(EVENTS[0].sectors[0]);
  const [seats, setSeats] = useState<SeatItem[]>([]);
  const [selectedSeatIds, setSelectedSeatIds] = useState<string[]>([]);
  const [occupiedSeatPrompt, setOccupiedSeatPrompt] = useState<string | null>(null);

  const [reserveIdemKey, setReserveIdemKey] = useState(() => newIdemKey('res'));
  const [paymentIdemKey, setPaymentIdemKey] = useState(() => newIdemKey('pay'));
  const [metodo, setMetodo] = useState<PaymentMethod>('pix');
  const [simulacao, setSimulacao] = useState<PaymentSimulation>('aprovar');
  const [demoMode, setDemoMode] = useState(false);

  const [activeReserva, setActiveReserva] = useState<ReservationResponse | null>(null);
  const [activeReservaSeats, setActiveReservaSeats] = useState<string[]>([]);
  const [totalTtlSeconds, setTotalTtlSeconds] = useState<number>(45);
  const [secondsLeft, setSecondsLeft] = useState<number>(0);
  const [vouchers, setVouchers] = useState<TicketVoucher[]>([]);
  const [initializing, setInitializing] = useState(false);
  const [loading, setLoading] = useState(false);
  const [toasts, setToasts] = useState<ToastMsg[]>([]);
  const [logs, setLogs] = useState<LogEntry[]>([]);

  const autoSeededRef = useRef(false);

  const pushToast = useCallback((text: string, tone: ToastMsg['tone'] = 'ok') => {
    const id = crypto.randomUUID();
    setToasts((prev) => [{ id, text, tone }, ...prev].slice(0, 3));
    window.setTimeout(() => {
      setToasts((prev) => prev.filter((t) => t.id !== id));
    }, 4500);
  }, []);

  const addLog = useCallback((action: string, detail: string, tone: LogEntry['tone'] = 'info') => {
    setLogs((prev) =>
      [{ id: crypto.randomUUID(), time: new Date().toLocaleTimeString('pt-BR'), action, detail, tone }, ...prev].slice(
        0,
        25
      )
    );
  }, []);

  const loginAs = (session: UserSession) => {
    sessionStorage.setItem(SESSION_KEY, JSON.stringify(session));
    setUser(session);
    setLoginError(null);
    addLog('Login', `${session.nome} (${session.usuarioId})`, 'info');
  };

  const handleLoginSubmit = (e: FormEvent) => {
    e.preventDefault();
    if (!loginUsername.trim() || loginPassword.trim().length < 3) {
      setLoginError('Informe seu usuário e uma senha com pelo menos 3 caracteres.');
      return;
    }
    loginAs(buildUserFromUsername(loginUsername));
  };

  const handleLogout = () => {
    sessionStorage.removeItem(SESSION_KEY);
    setUser(null);
    setSelectedSeatIds([]);
    setActiveReserva(null);
    setActiveReservaSeats([]);
    setOccupiedSeatPrompt(null);
  };

  const refreshSeats = useCallback(async () => {
    const seedAndLoad = async () => {
      autoSeededRef.current = true;
      setInitializing(true);
      try {
        await carregarDemoEventos();
        const seeded = await listarAssentos(selectedEvent.id, selectedSector.id);
        setSeats(seeded.assentos.slice(0, 100));
        addLog('Auto-seed', 'Bilheteria inicializada automaticamente com os 5 eventos.', 'ok');
      } catch {
        setSeats([]);
      } finally {
        setInitializing(false);
      }
    };

    try {
      const data = await listarAssentos(selectedEvent.id, selectedSector.id);
      if (data.assentos.length === 0 && !autoSeededRef.current) {
        await seedAndLoad();
        return;
      }
      setSeats(data.assentos.slice(0, 100));
    } catch {
      if (!autoSeededRef.current) {
        await seedAndLoad();
      }
    }
  }, [selectedEvent.id, selectedSector.id, addLog]);

  useEffect(() => {
    if (!user) return;
    setSelectedSeatIds([]);
    setOccupiedSeatPrompt(null);
    refreshSeats();
    const timer = window.setInterval(refreshSeats, 2500);
    return () => window.clearInterval(timer);
  }, [user, refreshSeats]);

  useEffect(() => {
    if (!activeReserva || activeReserva.status !== 'reservada') {
      setSecondsLeft(0);
      return;
    }

    const tick = async () => {
      const diff = Math.max(0, Math.ceil((new Date(activeReserva.expira_em).getTime() - Date.now()) / 1000));
      setSecondsLeft(diff);
      if (diff === 0) {
        try {
          const updated = await consultarReserva(activeReserva.reserva_id);
          setActiveReserva(updated);
          if (updated.status === 'expirada') {
            pushToast('Tempo esgotado! Seus assentos voltaram a ficar disponíveis no mapa.', 'warn');
            addLog('TTL Expirado', `Reserva ${updated.reserva_id.slice(0, 8)} liberada.`, 'warn');
            refreshSeats();
          }
        } catch {
          // ignora
        }
      }
    };

    tick();
    const interval = window.setInterval(tick, 1000);
    return () => window.clearInterval(interval);
  }, [activeReserva, addLog, pushToast, refreshSeats]);

  const seatsByRow = useMemo(() => {
    const map = new Map<string, SeatItem[]>();
    for (const s of seats) {
      const parts = s.assento_id.split('-');
      const rowKey = parts.length >= 2 ? parts[parts.length - 2] : '01';
      if (!map.has(rowKey)) map.set(rowKey, []);
      map.get(rowKey)!.push(s);
    }
    return [...map.entries()].sort((a, b) => a[0].localeCompare(b[0]));
  }, [seats]);

  const handleResetCatalog = async () => {
    setLoading(true);
    try {
      await carregarDemoEventos();
      setActiveReserva(null);
      setActiveReservaSeats([]);
      setSelectedSeatIds([]);
      setOccupiedSeatPrompt(null);
      pushToast('Bilheteria resetada! Todos os assentos estão disponíveis novamente.', 'ok');
      addLog('Reset Catálogo', '5 eventos recarregados (TTL=45s).', 'ok');
      await refreshSeats();
    } finally {
      setLoading(false);
    }
  };

  const handleSeatClick = (seat: SeatItem) => {
    if (seat.status === 'vendido') return;

    // Se clicar num assento amarelo (reservado por outro), oferece teste limpo de conflito 409 sem poluir o carrinho!
    if (seat.status === 'reservado') {
      setOccupiedSeatPrompt(seat.assento_id);
      return;
    }

    setOccupiedSeatPrompt(null);
    setSelectedSeatIds((prev) => {
      if (prev.includes(seat.assento_id)) return prev.filter((id) => id !== seat.assento_id);
      if (prev.length >= 4) {
        pushToast('Você pode selecionar no máximo 4 assentos por pedido.', 'warn');
        return prev;
      }
      return [...prev, seat.assento_id];
    });
  };

  const handleTestConflictOnOccupied = async (assentoId: string) => {
    if (!user) return;
    setLoading(true);
    try {
      const res = await reservarAssentos(selectedEvent.id, user.usuarioId, [assentoId], newIdemKey('conflict'));
      if (res.status === 409) {
        pushToast(`Bloqueado (HTTP 409 Conflict): ${assentoId} já pertence a outra reserva ativa!`, 'err');
        addLog(`Conflito 409 (${user.username})`, `Tentativa em ${assentoId} bloqueada em ${res.elapsedMs}ms.`, 'err');
      } else if ((res.status === 200 || res.status === 201) && 'reserva_id' in res.data) {
        pushToast(`O assento ${assentoId} acabou de expirar/liberar e agora é seu!`, 'ok');
        const ttl = Math.max(1, Math.ceil((new Date(res.data.expira_em).getTime() - Date.now()) / 1000));
        setTotalTtlSeconds(ttl);
        setActiveReserva(res.data);
        setActiveReservaSeats([assentoId]);
      }
      setOccupiedSeatPrompt(null);
      await refreshSeats();
    } finally {
      setLoading(false);
    }
  };

  const handleReserve = async (burst = false) => {
    if (!user || selectedSeatIds.length === 0) return;
    setLoading(true);
    try {
      const seatsToReserve = [...selectedSeatIds];
      const count = burst ? 5 : 1;
      const results = await Promise.all(
        Array.from({ length: count }, () =>
          reservarAssentos(selectedEvent.id, user.usuarioId, seatsToReserve, reserveIdemKey)
        )
      );

      if (burst) {
        const uniqueIds = [...new Set(results.map((r) => ('reserva_id' in r.data ? r.data.reserva_id : `HTTP ${r.status}`)))];
        addLog(
          `Idempotência 5× (${user.username})`,
          `HTTP [${results.map((r) => r.status).join(', ')}] -> ${uniqueIds.length} reserva única`,
          uniqueIds.length === 1 ? 'ok' : 'warn'
        );
      }

      const ok = results.find((r) => (r.status === 200 || r.status === 201) && 'reserva_id' in r.data);
      if (ok && 'reserva_id' in ok.data) {
        const ttl = Math.max(1, Math.ceil((new Date(ok.data.expira_em).getTime() - Date.now()) / 1000));
        setTotalTtlSeconds(ttl);
        setActiveReserva(ok.data);
        setActiveReservaSeats(seatsToReserve);
        setSelectedSeatIds([]);
        setPaymentIdemKey(newIdemKey('pay'));
        pushToast(
          burst
            ? `5 cliques simultâneos -> apenas 1 reserva criada! Prossiga para o pagamento.`
            : `Assentos reservados por ${ttl}s! Conclua o pagamento ao lado.`,
          'ok'
        );
        if (!burst) {
          addLog(`Reserva (${ok.status})`, `${seatsToReserve.join(', ')} (${ok.elapsedMs}ms)`, 'ok');
        }
      } else {
        const first = results[0];
        pushToast(
          first.status === 409
            ? 'Ops! Alguém acabou de reservar um desses assentos (HTTP 409 Conflict).'
            : `Não foi possível reservar (HTTP ${first.status}).`,
          'err'
        );
        addLog(`Reserva recusada (${first.status})`, `${seatsToReserve.join(', ')} (${first.elapsedMs}ms)`, 'err');
      }
      await refreshSeats();
    } finally {
      setLoading(false);
    }
  };

  const handleSimulateRace = async () => {
    if (!user || selectedSeatIds.length === 0) return;
    setLoading(true);
    const rivalId = user.usuarioId === 'U000001' ? 'U000002' : 'U000001';
    const rivalName = user.usuarioId === 'U000001' ? 'John Victor' : 'Flávio Filho';
    const alvo = [...selectedSeatIds];

    try {
      const [resUser, resRival] = await Promise.all([
        reservarAssentos(selectedEvent.id, user.usuarioId, alvo, newIdemKey('race-a')),
        reservarAssentos(selectedEvent.id, rivalId, alvo, newIdemKey('race-b')),
      ]);

      const userWon = resUser.status === 201 || resUser.status === 200;
      const rivalWon = resRival.status === 201 || resRival.status === 200;

      addLog(
        `Corrida 2 Usuários`,
        `${user.nome}: HTTP ${resUser.status} | ${rivalName}: HTTP ${resRival.status}`,
        userWon !== rivalWon ? 'ok' : 'err'
      );

      if (userWon && 'reserva_id' in resUser.data) {
        const ttl = Math.max(1, Math.ceil((new Date(resUser.data.expira_em).getTime() - Date.now()) / 1000));
        setTotalTtlSeconds(ttl);
        setActiveReserva(resUser.data);
        setActiveReservaSeats(alvo);
        setSelectedSeatIds([]);
        setPaymentIdemKey(newIdemKey('pay'));
        pushToast(`${user.nome} venceu a disputa (201)! ${rivalName} foi bloqueado com 409.`, 'ok');
      } else if (rivalWon) {
        setSelectedSeatIds([]);
        pushToast(`${rivalName} garantiu antes (201)! Sua tentativa recebeu 409 (zero overbooking).`, 'warn');
      } else {
        pushToast('Assento já ocupado (409 para ambos).', 'err');
      }
      await refreshSeats();
    } finally {
      setLoading(false);
    }
  };

  const handlePay = async (burst = false) => {
    if (!user || !activeReserva) return;
    setLoading(true);
    try {
      const count = burst ? 5 : 1;
      const results = await Promise.all(
        Array.from({ length: count }, () =>
          pagarReserva(activeReserva.reserva_id, simulacao, paymentIdemKey, metodo)
        )
      );

      const first = results[0];
      addLog(
        burst ? `Idempotência 5× Pagamento` : `Pagamento [${simulacao}] (${first.status})`,
        burst ? `HTTP [${results.map((r) => r.status).join(', ')}]` : `${first.elapsedMs}ms`,
        first.status === 200 ? 'ok' : first.status === 402 ? 'warn' : 'err'
      );

      const updated = await consultarReserva(activeReserva.reserva_id);
      setActiveReserva(updated);
      setReserveIdemKey(newIdemKey('res'));

      if (updated.status === 'confirmada') {
        const novoVoucher: TicketVoucher = {
          reservaId: updated.reserva_id,
          eventoTitle: selectedEvent.title,
          venue: selectedEvent.venue,
          dateLabel: selectedEvent.dateLabel,
          setor: selectedSector.label,
          assentos: activeReservaSeats,
          titular: user.nome,
          valorCentavos: updated.valor_total,
          metodo,
          emitidoEm: new Date().toLocaleTimeString('pt-BR'),
        };
        setVouchers((prev) => [novoVoucher, ...prev.filter((v) => v.reservaId !== updated.reserva_id)]);
        pushToast('Pagamento aprovado! Seu ingresso digital já está disponível.', 'ok');
      } else if (updated.status === 'recusada' || updated.status === 'cancelada') {
        pushToast('Pagamento recusado (402). A SAGA liberou os assentos de volta no mapa!', 'warn');
      } else if (updated.status === 'expirada') {
        pushToast('Reserva expirada (409). Nenhuma cobrança foi realizada.', 'err');
      }
      await refreshSeats();
    } finally {
      setLoading(false);
    }
  };

  // Etapa atual do stepper guiado (1, 2 ou 3)
  const currentStep =
    activeReserva?.status === 'reservada' ? 2 : activeReserva?.status === 'confirmada' ? 3 : 1;

  if (!user) {
    return (
      <div className="login-page">
        <div className="login-card">
          <div className="brand-row">
            <span className="brand-dot" />
            <span className="brand-name">Ingressos<strong>Live</strong></span>
          </div>
          <h1>Acesse sua conta</h1>
          <p className="login-sub">
            Escolha um perfil rápido ou digite qualquer usuário e senha. Cada aba do navegador fica em uma sessão
            independente para você simular 2 clientes disputando o mesmo assento!
          </p>

          <div className="quick-users">
            <button type="button" className="quick-user-btn" onClick={() => loginAs(buildUserFromUsername('flavio'))}>
              <span className="avatar" style={{ background: '#6366f1' }}>FF</span>
              <div>
                <strong>Entrar como Flávio</strong>
                <small>flavio · U000001</small>
              </div>
            </button>
            <button type="button" className="quick-user-btn" onClick={() => loginAs(buildUserFromUsername('john'))}>
              <span className="avatar" style={{ background: '#ec4899' }}>JV</span>
              <div>
                <strong>Entrar como John</strong>
                <small>john · U000002</small>
              </div>
            </button>
          </div>

          <div className="divider"><span>ou entre com outro usuário</span></div>

          <form onSubmit={handleLoginSubmit} className="login-form">
            <input
              type="text"
              placeholder="Usuário (ex.: maria, ana, carlos)"
              value={loginUsername}
              onChange={(e) => setLoginUsername(e.target.value)}
            />
            <input
              type="password"
              placeholder="Senha (qualquer senha com 3+ caracteres)"
              value={loginPassword}
              onChange={(e) => setLoginPassword(e.target.value)}
            />
            {loginError && <div className="inline-err">{loginError}</div>}
            <button type="submit" className="btn-primary full-width">
              Entrar
            </button>
          </form>
        </div>
      </div>
    );
  }

  const counts = {
    disponivel: seats.filter((s) => s.status === 'disponivel').length,
    reservado: seats.filter((s) => s.status === 'reservado').length,
    vendido: seats.filter((s) => s.status === 'vendido').length,
  };
  const estimatedTotal = selectedSeatIds.length * selectedSector.precoCentavos;
  const ttlPercent = totalTtlSeconds > 0 ? Math.min(100, (secondsLeft / totalTtlSeconds) * 100) : 0;

  return (
    <div className="page">
      {/* Toasts flutuantes (não empurram o layout!) */}
      <div className="toast-stack">
        {toasts.map((t) => (
          <div key={t.id} className={`toast ${t.tone}`}>
            <span>{t.tone === 'ok' ? '✓' : t.tone === 'warn' ? '!' : '✕'}</span>
            <p>{t.text}</p>
          </div>
        ))}
      </div>

      {/* Navbar limpa */}
      <nav className="navbar">
        <div className="nav-inner">
          <div className="brand-row">
            <span className="brand-dot" />
            <span className="brand-name">Ingressos<strong>Live</strong></span>
          </div>

          <div className="nav-right">
            <button
              className="btn-ghost"
              onClick={() => window.open(window.location.href, '_blank')}
              title="Abre uma nova aba com sessão independente para entrar como outro usuário"
            >
              + Nova Aba (2º Usuário)
            </button>
            <button
              className={`btn-toggle ${demoMode ? 'active' : ''}`}
              onClick={() => setDemoMode((v) => !v)}
            >
              {demoMode ? 'Simulador: ON' : 'Modo Simulador'}
            </button>
            <div className="user-chip">
              <span className="avatar sm" style={{ background: user.avatarColor }}>
                {user.nome.slice(0, 2).toUpperCase()}
              </span>
              <span className="user-name">{user.nome}</span>
              <button className="btn-logout" onClick={handleLogout}>Sair</button>
            </div>
          </div>
        </div>
      </nav>

      {/* Hero Banner */}
      <section className="hero" style={{ background: selectedEvent.accent }}>
        <div className="hero-inner">
          <div>
            <span className="hero-cat">{selectedEvent.category}</span>
            <h1>{selectedEvent.title}</h1>
            <p className="hero-meta">
              {selectedEvent.dateLabel} · {selectedEvent.venue} ·{' '}
              <strong>{counts.disponivel} ingressos livres</strong> neste setor
            </p>
          </div>

          {/* Stepper visual guiado */}
          <div className="stepper">
            <div className={`step ${currentStep >= 1 ? 'active' : ''}`}>
              <span>1</span> Assentos
            </div>
            <div className="step-line" />
            <div className={`step ${currentStep >= 2 ? 'active' : ''}`}>
              <span>2</span> Pagamento
            </div>
            <div className="step-line" />
            <div className={`step ${currentStep >= 3 ? 'active' : ''}`}>
              <span>3</span> Ingresso
            </div>
          </div>
        </div>
      </section>

      <div className="container">
        {/* Seletor de Eventos */}
        <div className="event-strip">
          {EVENTS.map((ev) => (
            <button
              key={ev.id}
              type="button"
              className={`event-pill ${ev.id === selectedEvent.id ? 'active' : ''}`}
              onClick={() => {
                setSelectedEvent(ev);
                setSelectedSector(ev.sectors[0]);
                setSelectedSeatIds([]);
                setOccupiedSeatPrompt(null);
              }}
            >
              <strong>{ev.title}</strong>
              <small>{ev.dateLabel} · {ev.venue}</small>
            </button>
          ))}
        </div>

        <main className="main-grid">
          {/* Mapa de Assentos */}
          <section className="card">
            <div className="map-top">
              <div>
                <h2>Selecione suas poltronas</h2>
                <p className="muted">Clique nos assentos verdes (até 4 por pedido)</p>
              </div>
              <div className="sector-tabs">
                {selectedEvent.sectors.map((sec) => (
                  <button
                    key={sec.id}
                    type="button"
                    className={`sector-tab ${sec.id === selectedSector.id ? 'active' : ''}`}
                    onClick={() => {
                      setSelectedSector(sec);
                      setSelectedSeatIds([]);
                      setOccupiedSeatPrompt(null);
                    }}
                  >
                    {sec.label} · <strong>{formatBRL(sec.precoCentavos)}</strong>
                  </button>
                ))}
              </div>
            </div>

            {occupiedSeatPrompt && (
              <div className="conflict-prompt">
                <span>
                  O assento <strong>{occupiedSeatPrompt}</strong> já está reservado por outra sessão.
                </span>
                <div className="conflict-prompt-actions">
                  <button
                    className="btn-warn-sm"
                    disabled={loading}
                    onClick={() => handleTestConflictOnOccupied(occupiedSeatPrompt)}
                  >
                    Tentar reservar mesmo assim (Testar 409)
                  </button>
                  <button className="btn-link" onClick={() => setOccupiedSeatPrompt(null)}>Fechar</button>
                </div>
              </div>
            )}

            <div className="stage-wrap">
              <div className="stage-arc">PALCO</div>
            </div>

            {initializing ? (
              <div className="empty-box">Preparando bilheteria e assentos...</div>
            ) : (
              <div className="rows-container">
                {seatsByRow.map(([rowNum, rowSeats]) => (
                  <div key={rowNum} className="seat-row">
                    <span className="row-label">Fila {rowNum}</span>
                    <div className="row-seats">
                      {rowSeats.map((seat) => {
                        const isSelected = selectedSeatIds.includes(seat.assento_id);
                        const seatNum = seat.assento_id.split('-').pop();
                        return (
                          <button
                            key={seat.assento_id}
                            type="button"
                            className={`chair ${seat.status} ${isSelected ? 'selected' : ''}`}
                            disabled={seat.status === 'vendido'}
                            onClick={() => handleSeatClick(seat)}
                            title={`${seat.assento_id} · ${seat.status} · ${formatBRL(selectedSector.precoCentavos)}`}
                          >
                            <span className="chair-back" />
                            <span className="chair-num">{seat.status === 'vendido' ? '✕' : seatNum}</span>
                          </button>
                        );
                      })}
                    </div>
                  </div>
                ))}
              </div>
            )}

            <div className="map-legend">
              <span><i className="dot avail" /> Disponível ({counts.disponivel})</span>
              <span><i className="dot sel" /> Selecionado ({selectedSeatIds.length})</span>
              <span><i className="dot res" /> Reservado ({counts.reservado})</span>
              <span><i className="dot sold" /> Vendido ({counts.vendido})</span>
            </div>
          </section>

          {/* Checkout + Meus Ingressos + Modo Simulador */}
          <aside className="checkout-col">
            <section className="card">
              <h2>{currentStep === 2 ? 'Finalizar Pagamento' : 'Resumo do Pedido'}</h2>

              {currentStep !== 2 ? (
                <>
                  {selectedSeatIds.length === 0 ? (
                    <div className="empty-cart">
                      Escolha de 1 a 4 poltronas verdes no mapa ao lado para iniciar sua reserva.
                    </div>
                  ) : (
                    <div className="cart-list">
                      {selectedSeatIds.map((id) => (
                        <div key={id} className="cart-row">
                          <div>
                            <strong>Poltrona {id.split('-').slice(-2).join('-')}</strong>
                            <small>{selectedSector.label}</small>
                          </div>
                          <div className="cart-price">
                            <span>{formatBRL(selectedSector.precoCentavos)}</span>
                            <button
                              type="button"
                              className="remove-btn"
                              onClick={() => setSelectedSeatIds((prev) => prev.filter((x) => x !== id))}
                            >
                              ✕
                            </button>
                          </div>
                        </div>
                      ))}
                      <div className="cart-total">
                        <span>Total</span>
                        <strong>{formatBRL(estimatedTotal)}</strong>
                      </div>
                    </div>
                  )}

                  <button
                    className="btn-primary full-width"
                    disabled={loading || selectedSeatIds.length === 0}
                    onClick={() => handleReserve(false)}
                  >
                    {selectedSeatIds.length > 0
                      ? `Continuar · ${formatBRL(estimatedTotal)}`
                      : 'Selecione assentos'}
                  </button>

                  {demoMode && (
                    <div className="sim-box">
                      <span className="sim-label">Controles de Simulação (Reserva)</span>
                      <div className="demo-actions">
                        <button
                          className="btn-outline"
                          disabled={loading || selectedSeatIds.length === 0}
                          onClick={handleSimulateRace}
                        >
                          Corrida 2 Usuários
                        </button>
                        <button
                          className="btn-outline"
                          disabled={loading || selectedSeatIds.length === 0}
                          onClick={() => handleReserve(true)}
                        >
                          Duplo Clique 5×
                        </button>
                      </div>
                      <button
                        className="btn-link full-width"
                        style={{ marginTop: 6 }}
                        onClick={handleResetCatalog}
                        disabled={loading}
                      >
                        Reiniciar todos os assentos (Reset)
                      </button>
                    </div>
                  )}
                </>
              ) : (
                <div className="checkout-box">
                  <div className="ttl-box">
                    <div className="ttl-head">
                      <span>Seus assentos estão reservados por:</span>
                      <strong className={secondsLeft <= 10 ? 'urgent-text' : ''}>{secondsLeft}s</strong>
                    </div>
                    <div className="ttl-bar">
                      <div
                        className={`ttl-fill ${secondsLeft <= 10 ? 'urgent' : ''}`}
                        style={{ width: `${ttlPercent}%` }}
                      />
                    </div>
                    <small className="muted">
                      {activeReservaSeats.map((s) => s.split('-').slice(-2).join('-')).join(', ')} ·{' '}
                      <strong>{formatBRL(activeReserva!.valor_total)}</strong>
                    </small>
                  </div>

                  <div className="method-group">
                    <button
                      type="button"
                      className={`method-btn ${metodo === 'pix' ? 'active' : ''}`}
                      onClick={() => setMetodo('pix')}
                    >
                      PIX
                    </button>
                    <button
                      type="button"
                      className={`method-btn ${metodo === 'cartao' ? 'active' : ''}`}
                      onClick={() => setMetodo('cartao')}
                    >
                      Cartão
                    </button>
                  </div>

                  {demoMode && (
                    <div className="sim-box" style={{ marginBottom: 12 }}>
                      <span className="sim-label">Strategy Pattern (Pagamento Simulado)</span>
                      <select
                        value={simulacao}
                        onChange={(e) => setSimulacao(e.target.value as PaymentSimulation)}
                      >
                        <option value="aprovar">aprovar — Aprova na hora</option>
                        <option value="recusar">recusar — Recusa e libera assento (SAGA)</option>
                        <option value="atrasar">atrasar — Delay 3s e aprova</option>
                      </select>
                    </div>
                  )}

                  <button className="btn-success full-width" disabled={loading} onClick={() => handlePay(false)}>
                    {loading ? 'Processando...' : `Pagar ${formatBRL(activeReserva!.valor_total)}`}
                  </button>

                  {demoMode && (
                    <button
                      className="btn-outline full-width"
                      style={{ marginTop: 8 }}
                      disabled={loading}
                      onClick={() => handlePay(true)}
                    >
                      Testar Duplo Clique no Pagamento (5×)
                    </button>
                  )}
                </div>
              )}
            </section>

            {/* Meus Ingressos Emitidos com QR Code */}
            {vouchers.length > 0 && (
              <section className="card">
                <h2>Meus Ingressos ({vouchers.length})</h2>
                <div className="voucher-stack">
                  {vouchers.map((v) => (
                    <div key={v.reservaId} className="ticket-card">
                      <div className="ticket-main">
                        <span className="ticket-badge">INGRESSO CONFIRMADO</span>
                        <h3>{v.eventoTitle}</h3>
                        <p className="ticket-meta">{v.dateLabel} · {v.venue}</p>
                        <p className="ticket-meta">
                          <strong>{v.titular}</strong> · Poltronas:{' '}
                          <strong>{v.assentos.map((a) => a.split('-').slice(-2).join('-')).join(', ')}</strong>
                        </p>
                        <div className="ticket-code">
                          <code>VCH-{v.reservaId.slice(0, 10).toUpperCase()}</code> · {formatBRL(v.valorCentavos)}
                        </div>
                      </div>
                      <TicketQr code={v.reservaId} />
                    </div>
                  ))}
                </div>
              </section>
            )}

            {/* Telemetria (somente visível no Modo Simulador para manter tela limpa!) */}
            {demoMode && (
              <section className="card">
                <h2>Telemetria ao Vivo</h2>
                <div className="log-list">
                  {logs.length === 0 ? (
                    <p className="muted">Sem eventos ainda.</p>
                  ) : (
                    logs.map((l) => (
                      <div key={l.id} className={`log-item ${l.tone}`}>
                        <div className="log-head">
                          <strong>{l.action}</strong>
                          <span>{l.time}</span>
                        </div>
                        <div className="log-detail">{l.detail}</div>
                      </div>
                    ))
                  )}
                </div>
              </section>
            )}
          </aside>
        </main>
      </div>
    </div>
  );
}
