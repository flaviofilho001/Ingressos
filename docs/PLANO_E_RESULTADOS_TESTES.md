# Plano e Resultados de Testes — Projeto Ingressos (Grupo 02)

Este documento consolida o plano de testes (unitários, integração, carga, pico, corrida, idempotência, expiração, compensação e caos) e registra os resultados reais coletados com a suíte `xUnit` e com o kit oficial [`rkulesza/esd-carga-tickets`](https://github.com/rkulesza/esd-carga-tickets).

---

## 1. Suíte Automatizada `xUnit` (`.NET 10` contra PostgreSQL 16 real)

- **`tests/ReservationService.Tests`:** `9/9` aprovados (domínio, parser Railway, lock local, corrida 30× simultânea, idempotência 5× paralela + replay, expiração TTL 2s e consumidores SAGA).
- **`tests/OrderPayment.Tests`:** `7/7` aprovados (Strategy Pattern `aprovar`/`recusar`/`atrasar`/`erro`, estorno de pagamento, máquina de estados `OrderSagaRecord` e coordenação de locks paralelos).
- **Total:** **`16/16` testes aprovados (`0` falhas, `0` avisos de compilação)**.
- **Bulk Load (`POST /_teste/carga` — 4,4 MB, 21.450 assentos + 50.000 usuários):** **`HTTP 201 Created` em ~458–720 ms** via PostgreSQL `COPY`.

---

## 2. Resultados Oficiais no Kit `esd-carga-tickets` (Perfil `padrao` — Todos os 6 Cenários, Pilha Completa de 8 Contêineres)

Comparativo oficial do perfil **`padrao`** (até 120 compras/s em `carga`, 300 compras/s em `pico`, 500 VUs em `corrida`) contra o servidor de referência (`referencia`, Python em memória), atingindo **zero violações e zero erros nos 6 cenários**:

| Cenário | Grupo | Violações | Erros | Rejeições (503) | Req/s | `reservar_p95` | `pagar_p95` | `fluxo_p95` | `listar_p95` | Reservas OK | Pag. Aprov. | Pag. Recus. | Assentos Vendidos | Duração |
| :--- | :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **`carga`** | **`grupo_02` (`padrao`)** | **`0`** | **`0`** | `0` | **`112,2`** | **`14,0 ms`** | **`44,9 ms`** | **`85 ms`** | `11,0 ms` | **`7.741`** | **`7.215`** | `526` | **`11.922`** | **`390,1 s`** |
| `carga` | `referencia` (`leve`) | `0` | `0` | `0` | `29,4` | `44,6 ms` | `48,1 ms` | `122,7 ms` | `8,1 ms` | `3.512` | `3.287` | `225` | `5.844` | `393,1 s` |
| **`pico`** | **`grupo_02` (`padrao`)** | **`0`** | **`0`** | `0` | **`237,8`** | **`21,6 ms`** | `66,8 ms` | **`127 ms`** | `16,3 ms` | **`6.629`** | **`6.177`** | `452` | **`10.419`** | **`135,1 s`** |
| `pico` | `referencia` (`leve`) | `0` | `0` | `0` | `55,9` | `45,5 ms` | `50,3 ms` | `130 ms` | `11,6 ms` | `2.573` | `2.413` | `160` | `4.369` | `136,7 s` |
| **`corrida`** | **`grupo_02` (`padrao`)** | **`0`** | **`0`** | `0` | **`1.746,9`** | `493,1 ms` | `375,3 ms` | `635 ms` | — | `41` | `41` | `0` | **`50 / 50`** | **`2,9 s`** |
| `corrida` | `referencia` (`leve`) | `0` | `0` | `0` | `635,0` | `55,9 ms` | `54,0 ms` | `95,9 ms` | — | `43` | `43` | `0` | `50 / 50` | `7,9 s` |
| **`idempotencia`** | **`grupo_02` (`padrao`)** | **`0`** | **`0`** | `0` | **`2.421,9`** | `101,9 ms` | `166,8 ms` | — | — | **`400`** | **`400`** | `0` | **`400`** | **`1,8 s`** |
| `idempotencia` | `referencia` (`leve`) | `0` | `0` | `0` | `731,6` | `47,3 ms` | `47,0 ms` | — | — | `400` | `400` | `0` | `400` | `6,0 s` |
| **`expiracao`** | **`grupo_02` (`padrao`)** | **`0`** | **`0`** | `0` | **`11,3`** | `54,7 ms` | — | — | **`7,6 ms`** | **`400`** | `0` | `0` | **`0`** | **`35,4 s`** |
| `expiracao` | `referencia` (`leve`) | `0` | `0` | `0` | `10,8` | `47,7 ms` | — | — | `42,9 ms` | `400` | `0` | `0` | `0` | `37,1 s` |
| **`compensacao`** | **`grupo_02` (`padrao`)** | **`0`** | **`0`** | `0` | **`71,8`** | `75,2 ms` | `140,0 ms` | — | **`6,0 ms`** | **`400`** | **`0`** | **`400`** | **`0`** | **`11,2 s`** |
| `compensacao` | `referencia` (`leve`) | `0` | `0` | `0` | `56,6` | `47,7 ms` | `47,8 ms` | — | `43,1 ms` | `400` | `0` | `400` | `0` | `14,2 s` |

---

## 3. Teste de Caos (`testes/caos.sh` — Queda do RabbitMQ durante `carga` `padrao`)

Executado em paralelo à carga oficial (`./testes/caos.sh ../Ingressos/kit-avaliacao/grupo_02.json 90 30`), derrubando abruptamente (`docker compose kill rabbitmq`) o broker AMQP aos `90 s` e mantendo-o fora do ar por **`31 s`** (`23:17:28` -> `23:17:59`) durante o pico de compras:

- **Violações de invariantes:** **`0`** (25/25 invariantes `OK` em `E1`, `E2` e `E3`)
- **Erros HTTP / Rejeições:** **`0` erros** (`taxa_erro = 0`, `rejeicoes_controladas = 0`)
- **Vendas e latência mantidas:** **`11.922` assentos vendidos**, **`7.215` vendas confirmadas ao cliente**, **`112,2 req/s`**, **`reservar_p95 = 13,9 ms`**, **`pagar_p95 = 45,7 ms`**, **`fluxo_p95 = 82 ms`**
- **Comportamento observado:** graças ao **Transactional Outbox** no `ReservationService` e à **SAGA em 2 Fases**, as transações locais de reserva e venda continuaram sem degradação enquanto o broker esteve fora do ar; os eventos de domínio acumulados em `reservation_schema."OutboxMessage"` foram drenados automaticamente pelo MassTransit assim que o `rabbitmq` foi reiniciado.

---

## 4. Principais Insights e Lições Aprendidas

1. **SAGA em 2 Fases (`Autorizar -> Confirmar Assento -> Capturar`) vs. gargalo de polling do Outbox no caminho crítico:** na primeira execução do perfil `padrao` (120–300 compras/s), enfileirar comandos de confirmação síncrona pelo `BusOutboxDeliveryService` (polling de thread única no PostgreSQL) acumulou fila acima do TTL de 20s, gerando cobranças aprovadas sem assento confirmado (`8.423` em `carga`, `2.190` em `pico`) e `82` liberações atrasadas em `compensacao`. Ao evoluir para **SAGA em 2 Fases** — autorizando no `PaymentService` (`Status = Autorizado`), confirmando ou liberando atomicamente no `ReservationService` (que persiste e publica eventos de domínio via **Transactional Outbox** no RabbitMQ), e somente então capturando (`Autorizado -> Aprovado`) ou estornando em caso de expiração — as violações caíram para **`0` nos 6 cenários do perfil `padrao`**, o `fluxo_p95` despencou de **15.522 ms para 85 ms** (`182×` mais rápido) e o sistema vendeu **11.922 assentos em `carga`** e **10.419 em `pico`** com **`0` erros**.
2. **Ajuste de pool PostgreSQL e HTTP em arquitetura multi-serviço:** originalmente os 3 microsserviços usavam `MaxPoolSize = 100` cada (`300` conexões somadas) contra o limite padrão de `100` do PostgreSQL, gerando erro `53300: sorry, too many clients already` sob a `corrida` de 500 VUs. Ao ajustar `max_connections = 300` no PostgreSQL, dimensionar os pools (`80 / 60 / 60` = `200 < 300`) e configurar `MaxConnectionsPerServer = 256` no `HttpClient` do orquestrador, os erros caíram para **`0`** e a vazão atingiu **`1.746,9 req/s`** em `corrida` e **`2.421,9 req/s`** em `idempotencia`.
3. **Inicialização multi-schema no EF Core:** `EnsureCreatedAsync()` ignora a criação de tabelas quando outro microsserviço já criou tabelas em outro schema do mesmo banco. A substituição por `IRelationalDatabaseCreator.CreateTablesAsync()` com checagem por `to_regclass('schema.tabela')` resolveu o boot paralelo dos 3 serviços.
4. **Resiliência a desconexão de cliente durante compensação:** as chamadas de compensação (`liberar` / `estornar`) e captura final no `OrderSagaService` usam `CancellationToken.None` (respeitando o timeout interno do `HttpClient`), impedindo que um cancelamento ou timeout do cliente no meio do voo interrompa o rollback distribuído.
