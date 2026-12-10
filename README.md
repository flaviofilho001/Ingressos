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

### C4 Nível 2 — Contêineres (Local Docker Compose & Nuvem Railway/Cloudflare)
```mermaid
flowchart TB
    Cliente["Cliente Web / Kit k6"] --> Edge["Cloudflare (Borda/SSL/WAF - Prod)\nou ApiGateway YARP :8080 (Local/Railway)"]
    Edge -->|"GET /eventos/*/assentos\nPOST /reservas\nGET /reservas/{id}\n/_teste/*"| Res["ReservationService (.NET 10)\n[Implementado - Flavio]"]
    Edge -.->|"POST /reservas/{id}/pagamento"| Ord["OrderSagaService (.NET 10)\n[Planejado - John]"]
    Edge -.->|"SPA"| Front["Frontend React + Vite\n[Planejado - John]"]

    Res <--> PG[("PostgreSQL 16\nreservation_schema\n+ Outbox/Inbox")]
    Res <--> Redis[("Redis 7\nCache + Idempotency Lock")]
    Res <-->|"AMQP (MassTransit Outbox)"| RMQ["RabbitMQ 3.13"]
    Ord -.->|"SAGA State Machine"| RMQ
    Pay["PaymentService (.NET 10)\nStrategy Pattern [Planejado - John]"] -.-> RMQ
```

---

## Status Atual do Repositório (`[Implementado]` vs `[Planejado]`)

Para manter total transparência entre o que já existe no código e o que está em desenvolvimento:

- `[Implementado]` Documentação arquitetural, 6 ADRs com trade-offs e Diagramas C4 ([`PROJETO_02_DOCUMENTACAO.txt`](./PROJETO_02_DOCUMENTACAO.txt))
- `[Implementado]` Solution `.NET 10` (`Ingressos.sln`) e contratos AMQP compartilhados (`services/Shared/Ingressos.Contracts`)
- `[Implementado]` **`ReservationService`** (`.NET 10` — frente Flávio):
  - Domínio, `Repository Pattern` (`ISeatRepository`, `IReservationRepository`, `IEventRepository`) e `Unit of Work` (`IUnitOfWork`) com EF Core 10 (`reservation_schema`)
  - Lock pessimista ordenado (`SELECT ... FOR UPDATE`) garantindo reserva tudo-ou-nada sem *overbooking* nem *deadlocks*
  - Carga em massa via PostgreSQL `COPY` (`NpgsqlBinaryImporter`) carregando os 21.450 assentos e 50.000 usuários do kit oficial em ~720 ms
  - **Transactional Outbox & Inbox** com MassTransit 8.5.7 + RabbitMQ
  - Consumidores da SAGA (`ReleaseSeatConsumer` e `ConfirmSeatReservationConsumer`) e `ReservationExpirationWorker` (TTL dinâmico)
  - Cache Redis com invalidação por *epoch* O(1) + lock distribuído para `Idempotency-Key` paralela
  - Concurrency Limiter retornando `503` (rejeição controlada) sob pico
- `[Implementado]` **`ApiGateway`** (`.NET 10` + YARP na porta `8080`) unificando rotas do contrato e coordenando `/_teste/*`
- `[Implementado]` `docker-compose.yml` funcional com Dockerfiles multi-stage `.NET 10` + `.dockerignore`
- `[Implementado]` Suíte de testes `xUnit` (`9/9` aprovados contra PostgreSQL 16 real) e CI estrito no GitHub Actions (`.github/workflows/ci.yml`)
- `[Implementado]` Adaptador oficial `kit-avaliacao/grupo_02.json`, configurações Railway (`railway.toml`), guia de deploy ([`docs/DEPLOY_RAILWAY_CLOUDFLARE.md`](./docs/DEPLOY_RAILWAY_CLOUDFLARE.md)), guia de implementação da frente do John ([`docs/GUIA_IMPLEMENTACAO_JOHN.md`](./docs/GUIA_IMPLEMENTACAO_JOHN.md)) e plano/resultados de testes ([`docs/PLANO_E_RESULTADOS_TESTES.md`](./docs/PLANO_E_RESULTADOS_TESTES.md))
- `[Planejado]` `OrderSagaService` (SAGA Orquestrada) e `PaymentService` (Strategy Pattern) — *frente do John (branch `John`)*
- `[Planejado]` Frontend SPA em React + TypeScript + Vite — *frente do John (branch `John`)*

---

## Documentação e Guias do Repositório

- **Arquitetura, ADRs e Trade-offs:** [`PROJETO_02_DOCUMENTACAO.txt`](./PROJETO_02_DOCUMENTACAO.txt)
- **Plano e Resultados de Testes (xUnit + `esd-carga-tickets`):** [`docs/PLANO_E_RESULTADOS_TESTES.md`](./docs/PLANO_E_RESULTADOS_TESTES.md)
- **Guia do que falta na frente do John (branch `John`):** [`docs/GUIA_IMPLEMENTACAO_JOHN.md`](./docs/GUIA_IMPLEMENTACAO_JOHN.md)
- **Guia de Deploy Railway + Cloudflare:** [`docs/DEPLOY_RAILWAY_CLOUDFLARE.md`](./docs/DEPLOY_RAILWAY_CLOUDFLARE.md)

---

## Como executar localmente

### 1. Subir todo o ambiente via Docker Compose
```bash
docker compose up -d --build
```
- **API Gateway Unificado (porta do kit):** `http://localhost:8080/health`
- **ReservationService (direto):** `http://localhost:5001/health`
- **RabbitMQ Management:** `http://localhost:15672` (`guest` / `guest`)
- **PostgreSQL 16:** `localhost:5433` (`ingressos_user` / `ingressos_password` / `ingressos_db`) — porta `5433` no host para não conflitar com PostgreSQL local no Windows
- **Redis 7:** `localhost:6379`

### 2. Compilar e rodar os testes `.NET 10`
```bash
dotnet restore Ingressos.sln
dotnet build Ingressos.sln --configuration Release --no-restore

# Todos os testes (unitários + integração contra o PostgreSQL do docker compose)
dotnet test Ingressos.sln --configuration Release --no-build --verbosity normal
```

### 3. Executar o kit de avaliação `esd-carga-tickets`
Com o Docker Compose no ar e o repositório `rkulesza/esd-carga-tickets` clonado ao lado:
```bash
# Cenário já validado com 0 violações (47,9 ms p95 reserva | 11,6 ms p95 listagem):
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json leve expiracao

# Após integrar a branch John (todos os 6 cenários):
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json padrao
```

---

## Ferramentas de IA utilizadas

Em conformidade com a exigência obrigatória da disciplina:

- **Quais ferramentas foram usadas:** **Antigravity / Gemini** (assistente de engenharia de software integrado ao ambiente local).
- **Em quais partes do trabalho cada ferramenta atuou:**
  - *Documentação e revisão arquitetural:* estruturação das 6 ADRs, correção dos diagramas C4 (Níveis 1 e 2) após o feedback do Projeto 02 e alinhamento ao contrato do kit `esd-carga-tickets`.
  - *Geração de código e infraestrutura:* criação da solution `.NET 10`, entidades de domínio, repositórios com lock pessimista ordenado (`SELECT ... FOR UPDATE`), `UnitOfWork`, carga em massa com PostgreSQL `COPY`, configuração do MassTransit Transactional Outbox/Inbox, cache Redis com invalidação por *epoch*, API Gateway YARP, Dockerfiles, `docker-compose.yml` e pipeline de CI estrito.
  - *Testes e diagnóstico:* geração da suíte `xUnit` (unitários e integração contra PostgreSQL real) e apoio no diagnóstico de falhas de build Docker e execução do `k6`.
- **Como a IA foi orientada:** fornecemos o enunciado completo do projeto (`EngSisDist-ProjetoFinal-2602.pdf`), o feedback escrito do professor sobre o Projeto 02, o repositório do kit oficial (`rkulesza/esd-carga-tickets`), a divisão de tarefas entre os dois integrantes e as restrições explícitas de stack (`.NET 10`, PostgreSQL, Redis, RabbitMQ, Railway e Cloudflare) e de commits incrementais por frente.
- **Avaliação honesta (o que funcionou, o que precisou ser corrigido e o que foi descartado):**
  - *O que funcionou bem:* o carregamento em massa via `NpgsqlBinaryImporter` (`COPY`) carregou 21.450 assentos + 50.000 usuários em `720 ms`; o lock pessimista ordenado + cache Redis atingiu `0` violações e `11,6 ms` p95 de listagem no cenário `expiracao` do kit oficial (`3,7×` mais rápido que o servidor de referência).
  - *O que precisou ser corrigido:*
    1. A primeira versão do projeto gerou IDs `Guid` e `docker-compose.yml` referenciando serviços ainda inexistentes; corrigimos após o feedback do professor e leitura do `CONTRATO.md` (IDs `string`, valores em centavos e compose contendo apenas serviços reais).
    2. A instalação automática do MassTransit puxou a versão `9.3.0` (comercial); fixamos explicitamente a versão `8.5.7` (Apache 2.0 open source).
    3. O build Docker falhou inicialmente no Windows por ausência de `.dockerignore` (copiando `obj/` do host para a imagem Linux), a porta `5432` conflitou com um PostgreSQL local do Windows (ajustada para `5433:5432`) e o `WebApplicationFactory` exigiu `UseSetting` + leitura diferida de `IConfiguration` para rodar os testes de integração.
  - *O que foi descartado:* uma proposta intermediária de Monolito Modular foi descartada por não atender ao requisito de arquitetura de microsserviços independentes; a abordagem de inserir `21.450` assentos via `EF Core AddRange` foi descartada em favor de PostgreSQL `COPY`.
