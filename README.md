# Ingressos — Venda de Ingressos com Reserva de Assentos (Grupo 02)

Sistema distribuído de venda de ingressos com reserva temporária de assentos (TTL), pagamento simulado, idempotência, SAGA para compensação e Transactional Outbox, estruturado em **Arquitetura de Microsserviços**.

## Equipe
- **Flávio Filho** (`@flaviofilho001` — Matrícula: `20230146390`)
- **John Victor** (`@johnvictor01` — Matrícula: `20220125879`)

## Status Atual do Repositório (`[Implementado]` vs `[Planejado]`)

Para manter total transparência entre o que já existe no código e o que faz parte da arquitetura-alvo:

- `[Implementado]` Documentação inicial de arquitetura, 6 ADRs e Diagramas C4 (`PROJETO_02_DOCUMENTACAO.txt`)
- `[Implementado]` Infraestrutura local via Docker Compose (`PostgreSQL 16`, `Redis 7`, `RabbitMQ 3.13` com esquemas isolados)
- `[Implementado]` Solution `.NET 10` (`Ingressos.sln`), contratos compartilhados (`Ingressos.Contracts`) e camada de domínio do `ReservationService`
- `[Implementado]` Pipeline de CI estrito no GitHub Actions (`.github/workflows/ci.yml` — falha se o build ou os testes quebrarem)
- `[Planejado]` Persistência EF Core 10, lock pessimista, Transactional Outbox, worker de TTL e API HTTP do `ReservationService` (branch `Flavio`)
- `[Planejado]` API Gateway YARP unificado + testes automatizados xUnit + adaptador `grupo_02.json` do kit `esd-carga-tickets` (branch `Flavio`)
- `[Planejado]` `OrderSagaService` (SAGA Orquestrada) e `PaymentService` (Strategy Pattern) (branch `John`)
- `[Planejado]` Frontend SPA em React + TypeScript + Vite (branch `John`)

## Stack Tecnológico
- **Arquitetura**: Microsserviços com `Database-per-Service` (esquemas isolados no PostgreSQL)
- **Backend**: C# / .NET 10 (ASP.NET Core Web API)
- **Bancos e Cache**: PostgreSQL 16 e Redis 7
- **Mensageria**: RabbitMQ 3.13 + MassTransit
- **Frontend `[Planejado]`**: React + TypeScript + Vite + Tailwind CSS
- **Deploy & Borda `[Planejado]`**: Railway (serviços e bancos) + Cloudflare (SSL, CDN, WAF, roteamento)

## Cronograma
- **Projeto 01**: Definição do grupo e tema (`09/10/2026`) — `[Concluído]`
- **Projeto 02**: Documentação arquitetural e setup inicial (`06/11/2026`) — `[Concluído]` — ver [`PROJETO_02_DOCUMENTACAO.txt`](./PROJETO_02_DOCUMENTACAO.txt)
- **Projeto 03**: Implementação dos microsserviços, integração e validação com o kit `esd-carga-tickets` — `[Em andamento]`

## Como executar localmente

### 1. Subir infraestrutura (PostgreSQL, Redis e RabbitMQ)
```bash
docker compose up -d
```
- **PostgreSQL 16**: `localhost:5432` (`ingressos_user` / `ingressos_password` / `ingressos_db`)
- **Redis 7**: `localhost:6379`
- **RabbitMQ Management**: `http://localhost:15672` (`guest` / `guest`)

### 2. Compilar a solução `.NET 10`
```bash
dotnet restore Ingressos.sln
dotnet build Ingressos.sln --configuration Release --no-restore
```

## Declaração de Uso de IA

Em conformidade com as diretrizes da disciplina, declaramos que ferramentas de Inteligência Artificial Generativa (**Antigravity / Gemini**) foram utilizadas como apoio durante o desenvolvimento deste projeto nas seguintes frentes:

1. **Apoio à documentação técnica e revisão arquitetural**: estruturação de ADRs, revisão de diagramas C4 e checagem de aderência ao contrato do kit de avaliação (`esd-carga-tickets`).
2. **Apoio à geração de boilerplate e testes**: criação de estrutura inicial de projetos `.NET 10`, configurações de Docker/CI e cenários de teste automatizados.

**Responsabilidade da equipe:** todas as decisões arquiteturais, modelagem de domínio, regras de concorrência, código-fonte, revisões de Pull Request e validações com o kit de avaliação foram analisados, compreendidos, adaptados e validados manualmente pelos integrantes da equipe (**Flávio Filho** e **John Victor**).
