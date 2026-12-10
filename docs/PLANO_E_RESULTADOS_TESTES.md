# Plano e Resultados de Testes — Projeto Ingressos (Grupo 02)

Este documento consolida o plano de testes (integração, carga, pico, corrida, idempotência, expiração, compensação e caos) e registra as métricas coletadas com o kit oficial [`rkulesza/esd-carga-tickets`](https://github.com/rkulesza/esd-carga-tickets) e com a suíte automatizada `xUnit`.

---

## 1. Estratégia de Testes

| Tipo de Teste | Ferramenta | O que valida | Status |
| :--- | :--- | :--- | :--- |
| **Testes Unitários (Domínio/Infra)** | `xUnit` (`DomainAndInfraTests`) | Regras de transição de `Assento`/`Reserva`, parser de URIs Railway e serialização local de lock. | `[Executado — 5/5 OK]` |
| **Testes de Integração (PostgreSQL + MassTransit)** | `xUnit` + `WebApplicationFactory` (`ReservationIntegrationTests`) | Corrida (30 threads -> 1 `201`, 29 `409`), idempotência 5x paralela + 1 replay, expiração TTL (2s) e consumidores SAGA (`ReleaseSeatCommand` e `ConfirmSeatReservationCommand`). | `[Executado — 4/4 OK]` |
| **Expiração sob carga (kit oficial)** | `k6` (`esd-carga-tickets` / `expiracao`) | 400 reservas não pagas no `E5`, verificação de TTL dinâmico (`20s`) e liberação total no PostgreSQL e Redis. | `[Executado — 0 violações]` |
| **Corrida / Exclusão Mútua (kit oficial)** | `k6` (`esd-carga-tickets` / `corrida`) | 500 VUs disputando 50 assentos no `E4`; meta: `50` vendidos, `0` duplicidades, `0` erros. | `[Aguardando OrderSaga/Payment — John]` |
| **Idempotência Paralela (kit oficial)** | `k6` (`esd-carga-tickets` / `idempotencia`) | 400 compras com 5 reservas e 5 pagamentos em paralelo por chave; meta: 1 reserva e 1 cobrança por compra. | `[Aguardando OrderSaga/Payment — John]` |
| **Compensação SAGA (kit oficial)** | `k6` (`esd-carga-tickets` / `compensacao`) | 400 pagamentos recusados; meta: `0` cobranças aprovadas e 100% dos assentos liberados via `ReleaseSeatCommand`. | `[Aguardando OrderSaga/Payment — John]` |
| **Carga Progressiva e Pico (kit oficial)** | `k6` (`esd-carga-tickets` / `carga` e `pico`) | Rampa até 120 compras/s (`carga`) e salto para 300 compras/s (`pico`); valida p95, vazão e rejeição controlada (`503`). | `[Aguardando OrderSaga/Payment — John]` |
| **Teste de Caos / Resiliência** | `testes/caos.sh` (`docker compose kill rabbitmq`) | Derrubada do RabbitMQ por 30s durante carga para comprovar durabilidade do Transactional Outbox. | `[Aguardando integração completa]` |

---

## 2. Resultados Coletados até o Momento (Frente Flávio — `ReservationService` + `ApiGateway`)

### 2.1 Suíte Automatizada `xUnit` (`.NET 10` contra PostgreSQL 16 real)
- **Total:** `9` testes executados — **`9` aprovados, `0` falhas** (`8,4 s`).
- **Carga em massa (`POST /_teste/carga` com `dados/carga.json` oficial — 4,4 MB, 21.450 assentos + 50.000 usuários):** **`HTTP 201 Created` em `720 ms`** utilizando PostgreSQL `COPY` (`NpgsqlBinaryImporter`).

### 2.2 Benchmark Oficial `esd-carga-tickets` — Cenário `expiracao` (Perfil `leve`)

| Grupo | Cenário | Violações | Erros | Reservas OK | Reservas Abertas Pós-TTL | Assentos Presos | `reservar_p95_ms` | `listar_p95_ms` | Duração |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`grupo_02` (Ingressos)** | `expiracao` | **`0`** | **`0`** | **`400`** | **`0`** | **`0`** | **`47,9 ms`** | **`11,6 ms`** | **`36,5 s`** |
| `referencia` (Python memória) | `expiracao` | `0` | `0` | `400` | `0` | `0` | `47,7 ms` | `42,9 ms` | `37,1 s` |

**Análise:** Mesmo persistindo todas as 400 reservas em PostgreSQL 16 com `SELECT ... FOR UPDATE` e gravando eventos no Transactional Outbox do MassTransit, a latência p95 de reserva (`47,9 ms`) empatou com o servidor de referência em memória (`47,7 ms`), e a listagem de assentos (`11,6 ms`) foi **~3,7× mais rápida** graças ao cache Redis com invalidação por *epoch* O(1).

---

## 3. Tabela Consolidada Final (a completar após merge da branch `John`)

| Cenário (Perfil `padrao`) | Violações | Req/s | `reservar_p95_ms` | `pagar_p95_ms` | `fluxo_p95_ms` | `taxa_erro` | Assentos Vendidos |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| `expiracao` (`leve` validado) | `0` | `11.0` | `47.9` | `0` | `0` | `0` | `0` |
| `corrida` | *pendente (John)* | — | — | — | — | — | — |
| `idempotencia` | *pendente (John)* | — | — | — | — | — | — |
| `compensacao` | *pendente (John)* | — | — | — | — | — | — |
| `carga` | *pendente (John)* | — | — | — | — | — | — |
| `pico` | *pendente (John)* | — | — | — | — | — | — |
