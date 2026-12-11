# Ingressos — Venda de Ingressos com Reserva de Assentos (Grupo 02)

Sistema distribuído de venda de ingressos com reserva temporária de assentos (TTL), pagamento simulado, idempotência, SAGA para compensação e Transactional Outbox, estruturado em **Arquitetura de Microsserviços**.

## Equipe
- **Flávio Filho** (`@flaviofilho001` — Matrícula: `20230146390`)
- **John Victor** (`@johnvictor01` — Matrícula: `20220125879`)

---

## Arquitetura (Diagramas C4 — Níveis 1 e 2)

### C4 Nível 1 — Contexto do Sistema
```mermaid
flowchart LR
    Cliente["[Pessoa]\nCliente\n(Compra ingressos)"] -->|"Consulta assentos,\nreserva e paga"| Sistema["[Sistema em Escopo]\nSistema de Venda de Ingressos"]
    Sistema -->|"Processa cobranca simulada\n(aprovar, recusar, atrasar)"| Pagamento["[Sistema Externo]\nProvedor de Pagamento (Simulado)"]
    Sistema -.->|"Envia comprovante/voucher\n(planejado)"| Notif["[Sistema Externo]\nServico de Notificacao"]
```

### C4 Nível 2 — Contêineres (Docker Compose Local & Nuvem Railway/Cloudflare)
```mermaid
flowchart TB
    Cliente["Cliente Web / Kit k6"] --> Edge["Cloudflare (Borda/SSL/WAF - Prod)\nou ApiGateway YARP :8080 (Local/Railway)"]
    Edge -->|"GET /eventos/*/assentos\nPOST /reservas\nGET /reservas/{id}\n/_teste/*"| Res["ReservationService (.NET 10)\n[Implementado - Flavio]"]
    Edge -->|"POST /reservas/{id}/pagamento"| Ord["OrderSagaService (.NET 10)\n[Implementado - John]"]
    Cliente -->|"HTTP :3000"| Front["Frontend React 19 + Vite\n[Implementado - John]"]
    Front -->|"/api/*"| Edge

    Res <--> PG[("PostgreSQL 16\nreservation_schema\norders_schema\npayments_schema")]
    Ord <--> PG
    Pay["PaymentService (.NET 10)\nStrategy Pattern [Implementado - John]"] <--> PG
    Res <--> Redis[("Redis 7\nCache + Idempotency Locks")]
    Ord <--> Redis
    Pay <--> Redis
    Res <-->|"AMQP (MassTransit Outbox)"| RMQ["RabbitMQ 3.13"]
    Ord <-->|"SAGA + Compensacao"| RMQ
    Ord -->|"POST /internal/pagamentos"| Pay
```

---

## Status Atual do Repositório (`[Implementado]` vs `[Planejado]`)

- `[Implementado]` Documentação arquitetural, 6 ADRs com trade-offs e Diagramas C4 ([`PROJETO_02_DOCUMENTACAO.txt`](./PROJETO_02_DOCUMENTACAO.txt))
- `[Implementado]` Solution `.NET 10` (`Ingressos.sln`) e contratos AMQP compartilhados (`services/Shared/Ingressos.Contracts`)
- `[Implementado]` **`ReservationService`** (`.NET 10` — frente Flávio): Repository + Unit of Work, lock pessimista ordenado (`SELECT ... FOR UPDATE`), carga em massa com PostgreSQL `COPY` (~458–720 ms), **Transactional Outbox & Inbox** (MassTransit 8.5.7), `ReservationExpirationWorker` (TTL dinâmico), cache Redis com invalidação por *epoch* O(1) e Concurrency Limiter (`503`).
- `[Implementado]` **`PaymentService`** (`.NET 10` — frente John): **Strategy Pattern** (`ApprovedPaymentStrategy`, `DeclinedPaymentStrategy`, `DelayedPaymentStrategy`, `NetworkErrorPaymentStrategy`), Repository + Unit of Work (`payments_schema`), fluxo de 2 fases (`Autorizar` -> `Capturar` ou `Estornar`) e idempotência paralela (Redis lock + índice único por chave e por reserva).
- `[Implementado]` **`OrderSagaService`** (`.NET 10` — frente John): **SAGA Orquestrada em 2 Fases** (`Autorizar Pagamento` -> `Confirmar/Liberar Assento` -> `Capturar/Estornar`) em `orders_schema`, com compensação automática em pagamento recusado (`402`) ou reserva expirada pós-atraso (`409` + estorno) e resiliência a desconexão de cliente durante o rollback.
- `[Implementado]` **`ApiGateway`** (`.NET 10` + YARP na porta `8080`) unificando rotas do contrato, CORS e coordenação de `/_teste/*`.
- `[Implementado]` **`Frontend SPA`** (`React 19 + TypeScript + Vite + Nginx` na porta `3000` — frente John): auto-seed inicial dos 5 eventos, login multi-sessão (`sessionStorage` + botão `+ Nova Aba` para testar 2 usuários competindo pelo mesmo assento), fluxo guiado em 3 etapas (`Assentos -> Pagamento -> Ingresso` com QR Code SVG), timer TTL regressivo e **`Modo Simulador`** recolhível (estratégia `aprovar`/`recusar`/`atrasar`, corrida simultânea, duplo clique `5×` e trilha de eventos).
- `[Implementado]` `docker-compose.yml` completo com 8 contêineres funcionais, CI estrito (`.NET 10` + `React`) e **`16/16` testes `xUnit`** aprovados.
- `[Implementado]` Validação completa com o kit oficial `esd-carga-tickets` no perfil **`padrao`**: **`0` violações e `0` erros nos 6 cenários** (`carga`, `pico`, `corrida`, `idempotencia`, `expiracao`, `compensacao`) + **teste de caos (`caos.sh` derrubando o `rabbitmq` por 30 s sob `carga` `padrao`) com `0` violações e `0` erros** — ver [`docs/PLANO_E_RESULTADOS_TESTES.md`](./docs/PLANO_E_RESULTADOS_TESTES.md).
- `[Implementado]` Guias de deploy em nuvem ([`docs/DEPLOY_RAILWAY_CLOUDFLARE.md`](./docs/DEPLOY_RAILWAY_CLOUDFLARE.md)) e adaptador oficial do kit ([`kit-avaliacao/grupo_02.json`](./kit-avaliacao/grupo_02.json)).
- `[Planejado]` Serviço externo real de envio de e-mails/notificações (fora do escopo do MVP).

---

## Como executar localmente

### 1. Subir todo o ambiente (8 contêineres) via Docker Compose
```bash
docker compose up -d --build
```
- **Frontend SPA (React):** `http://localhost:3000` *(os 5 eventos demo são carregados automaticamente ao entrar; use "+ Nova Aba (2º Usuário)" para simular disputa simultânea)*
- **API Gateway Unificado (porta do kit):** `http://localhost:8080/health`
- **ReservationService:** `http://localhost:5001/health`
- **OrderSagaService:** `http://localhost:5002/health`
- **PaymentService:** `http://localhost:5003/health`
- **RabbitMQ Management:** `http://localhost:15672` (`guest` / `guest`)
- **PostgreSQL 16:** `localhost:5433` (`ingressos_user` / `ingressos_password` / `ingressos_db`)
- **Redis 7:** `localhost:6379`

### 2. Compilar e rodar todos os 16 testes `.NET 10`
```bash
dotnet restore Ingressos.sln
dotnet build Ingressos.sln --configuration Release --no-restore
dotnet test Ingressos.sln --configuration Release --no-build --verbosity normal
```

### 3. Executar o kit de avaliação `esd-carga-tickets`
```bash
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json leve
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json padrao
```

---

## Ferramentas de IA utilizadas

Em conformidade com a exigência obrigatória da disciplina:

- **Quais ferramentas foram usadas:** **Antigravity / Gemini** (assistente de engenharia de software integrado ao ambiente local).
- **Em quais partes do trabalho cada ferramenta atuou:**
  - *Documentação e revisão arquitetural:* estruturação das 6 ADRs, correção dos diagramas C4 (Níveis 1 e 2) após o feedback do Projeto 02 e alinhamento ao contrato do kit `esd-carga-tickets`.
  - *Geração de código e infraestrutura:* criação da solution `.NET 10`, `ReservationService` (lock pessimista ordenado, `COPY` bulk load, Transactional Outbox, Redis epoch cache), `PaymentService` (Strategy Pattern + idempotência), `OrderSagaService` (SAGA Orquestrada + compensação), `ApiGateway` (YARP), Frontend SPA (`React 19 + TypeScript`), Dockerfiles, `docker-compose.yml` e CI estrito.
  - *Testes e diagnóstico de desempenho:* geração dos 16 testes `xUnit` e diagnóstico de gargalos reais sob carga (esgotamento de conexões PostgreSQL `53300`, inicialização multi-schema EF Core e build Docker no Windows).
- **Como a IA foi orientada:** fornecemos o enunciado completo (`EngSisDist-ProjetoFinal-2602.pdf`), o feedback escrito do professor sobre o Projeto 02, o kit oficial (`rkulesza/esd-carga-tickets`), a divisão de responsabilidades da equipe e os resultados reais de cada execução de testes e k6 para ciclos iterativos de correção.
- **Avaliação honesta (o que funcionou, o que precisou ser corrigido e o que foi descartado):**
  - *O que funcionou bem:* o carregamento via PostgreSQL `COPY` (`~458–720 ms`), o cache Redis com *epoch* O(1) (`6–11 ms` p95 de listagem), o Strategy Pattern desacoplado, a **SAGA em 2 Fases** + **Transactional Outbox** atingindo **`0` violações e `0` erros nos 6 cenários do perfil `padrao`** (`11.922` assentos vendidos em `carga` com `fluxo_p95 = 85 ms`, `10.419` em `pico`, `1.746,9 req/s` e `50/50` na `corrida`, `2.421,9 req/s` na `idempotencia`) e **`0` violações no teste de caos** (queda de 30 s do `rabbitmq` sob `carga` `padrao`).
  - *O que precisou ser corrigido:*
    1. IDs inicialmente modelados como `Guid` foram corrigidos para `string` e valores para inteiros em centavos após leitura do `CONTRATO.md`.
    2. MassTransit `9.3.0` (comercial) foi substituído por `8.5.7` (Apache 2.0 open source).
    3. `.dockerignore` foi criado para impedir cópia de `bin/`/`obj/` do Windows para o container Linux; porta `5432` foi mapeada para `5433` no host Windows; `EnsureCreatedAsync()` foi substituído por `IRelationalDatabaseCreator.CreateTablesAsync()` para suportar múltiplos schemas no mesmo PostgreSQL.
    4. Pools Npgsql foram dimensionados (`80/60/60` com `max_connections=300`) e `MaxConnectionsPerServer=256` configurado após detectar `53300: too many clients already` na primeira rodada da `corrida`.
    5. Na primeira execução do perfil `padrao` (`120–300 compras/s`), o polling de thread única do `BusOutbox` no caminho síncrono do `OrderSagaService` atrasou confirmações além do TTL de 20 s; a evolução para **SAGA em 2 Fases (`Autorizar -> Confirmar Assento [com Outbox] -> Capturar`)** zerou todas as violações e reduziu o `fluxo_p95` de `15.522 ms` para `85 ms`.
  - *O que foi descartado:* uma proposta intermediária de Monolito Modular foi descartada para manter arquitetura real de microsserviços; inserção em massa via `EF Core AddRange` foi descartada em favor de PostgreSQL `COPY`; polling síncrono do Outbox no caminho crítico do `OrderSagaService` foi substituído pela SAGA em 2 Fases mantendo o Transactional Outbox para eventos de domínio no `ReservationService`.
