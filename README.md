# Ingressos — Venda de Ingressos com Reserva de Assentos (Grupo 02)

Sistema distribuído de venda de ingressos com reserva temporária de assentos (TTL), pagamento simulado, idempotência, SAGA para compensação e Transactional Outbox, estruturado em **Arquitetura de Microsserviços**.

## Equipe
- **Flávio Filho** (`@flaviofilho001` — Matrícula: `20230146390`)
- **John Victor** (`@johnvictor01` — Matrícula: `20220125879`)

## Status Atual do Repositório (`[Implementado]` vs `[Planejado]`)

Para manter total transparência entre o que já existe no código e o que faz parte da arquitetura-alvo:

- `[Implementado]` Documentação de arquitetura, 6 ADRs e Diagramas C4 Níveis 1 e 2 corrigidos (`PROJETO_02_DOCUMENTACAO.txt`)
- `[Implementado]` Solution `.NET 10` (`Ingressos.sln`) e contratos AMQP compartilhados (`services/Shared/Ingressos.Contracts`)
- `[Implementado]` Microsserviço **`ReservationService`** (`.NET 10`):
  - Domínio, `Repository Pattern` e `Unit of Work` com `EF Core 10` (`reservation_schema`)
  - Lock pessimista ordenado (`SELECT ... FOR UPDATE`) prevenindo *double-booking* e *deadlocks*
  - Carga em massa com PostgreSQL `COPY` (`NpgsqlBinaryImporter`) para os 21.450 assentos e 50.000 usuários do kit `esd-carga-tickets`
  - **Transactional Outbox / Inbox** com MassTransit 8.5.7 + RabbitMQ
  - Consumidores da SAGA (`ReleaseSeatConsumer` e `ConfirmSeatReservationConsumer`) e `ReservationExpirationWorker` (TTL dinâmico)
  - Cache Redis com invalidação por *epoch* O(1) + lock distribuído para `Idempotency-Key` paralela
  - Concurrency Limiter retornando `503` (rejeição controlada) sob pico
- `[Implementado]` **`ApiGateway`** (`.NET 10` + YARP na porta `8080`) unificando rotas do contrato e coordenando `/_teste/*`
- `[Implementado]` `docker-compose.yml` funcional com Dockerfiles reais (`postgres`, `redis`, `rabbitmq`, `reservation-service`, `api-gateway`)
- `[Implementado]` Suíte de testes automatizados `xUnit` (`tests/ReservationService.Tests` — unitários + integração PostgreSQL) e pipeline de CI estrito (`.github/workflows/ci.yml`)
- `[Implementado]` Adaptador oficial `kit-avaliacao/grupo_02.json` e guia de deploy Railway + Cloudflare (`docs/DEPLOY_RAILWAY_CLOUDFLARE.md`)
- `[Planejado]` Microsserviço `OrderSagaService` (SAGA Orquestrada) e `PaymentService` (Strategy Pattern) — *em desenvolvimento na branch `John`*
- `[Planejado]` Frontend SPA em React + TypeScript + Vite — *em desenvolvimento na branch `John`*

## Stack Tecnológico
- **Arquitetura**: Microsserviços com `Database-per-Service` (esquemas isolados no PostgreSQL)
- **Backend**: C# / .NET 10 (ASP.NET Core Web API + YARP Reverse Proxy)
- **Bancos e Cache**: PostgreSQL 16 e Redis 7
- **Mensageria**: RabbitMQ 3.13 + MassTransit 8.5.7 (Apache 2.0)
- **Frontend `[Planejado]`**: React + TypeScript + Vite + Tailwind CSS
- **Deploy & Borda**: Railway (`railway.toml` configurado) + Cloudflare (ver [`docs/DEPLOY_RAILWAY_CLOUDFLARE.md`](./docs/DEPLOY_RAILWAY_CLOUDFLARE.md))

## Como executar localmente

### 1. Subir todo o ambiente via Docker Compose
```bash
docker compose up -d --build
```
- **API Gateway Unificado (porta do kit)**: `http://localhost:8080/health`
- **ReservationService (direto)**: `http://localhost:5001/health`
- **RabbitMQ Management**: `http://localhost:15672` (`guest` / `guest`)
- **PostgreSQL 16**: `localhost:5433` (`ingressos_user` / `ingressos_password` / `ingressos_db`) — porta `5433` no host para não conflitar com PostgreSQL local instalado no Windows
- **Redis 7**: `localhost:6379`

### 2. Compilar e rodar os testes `.NET 10`
```bash
dotnet restore Ingressos.sln
dotnet build Ingressos.sln --configuration Release --no-restore

# Somente testes unitários (sem precisar do Docker ligado)
dotnet test Ingressos.sln --configuration Release --no-build --filter "Category!=Integration"

# Todos os testes (unitários + integração contra o PostgreSQL do docker compose)
dotnet test Ingressos.sln --configuration Release --no-build
```

## Declaração de Uso de IA

Em conformidade com as diretrizes da disciplina, declaramos que ferramentas de Inteligência Artificial Generativa (**Antigravity / Gemini**) foram utilizadas como apoio durante o desenvolvimento deste projeto nas seguintes frentes:

1. **Apoio à documentação técnica e revisão arquitetural**: estruturação de ADRs, revisão de diagramas C4 e checagem de aderência ao contrato do kit de avaliação (`esd-carga-tickets`).
2. **Apoio à geração de código e testes**: estruturação de projetos `.NET 10`, implementação de repositórios, configurações de MassTransit Outbox, Docker/CI e testes automatizados `xUnit`.

**Responsabilidade da equipe:** todas as decisões arquiteturais, modelagem de domínio, regras de concorrência, código-fonte, revisões de Pull Request e validações com o kit de avaliação foram analisados, compreendidos, adaptados e validados manualmente pelos integrantes da equipe (**Flávio Filho** e **John Victor**).
