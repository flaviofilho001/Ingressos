# Guia de Deploy (Railway + Cloudflare), Integração e Kit de Avaliação

Este guia documenta os passos manuais para implantar o projeto **Ingressos (Grupo 02)** no **Railway** com borda no **Cloudflare**, integrar os serviços do **John** (`OrderSagaService`, `PaymentService`, `Frontend`) e executar o kit oficial [`rkulesza/esd-carga-tickets`](https://github.com/rkulesza/esd-carga-tickets).

---

## 1. Passo a Passo no Railway

1. Acesse [railway.app](https://railway.app), autentique-se com o GitHub (`flaviofilho001`) e crie um novo projeto vazio chamado **`Ingressos`**.
2. Adicione os serviços de infraestrutura gerenciados dentro do mesmo projeto (para trafegar na rede privada `*.railway.internal` sem custo de egress):
   - **+ Create -> Database -> Add PostgreSQL** (PostgreSQL 16)
   - **+ Create -> Database -> Add Redis** (Redis 7)
   - **+ Create -> Template -> RabbitMQ** (template oficial com management)
3. *(Opcional, mas recomendado)* No serviço **Postgres -> Query**, execute `docker/init-schemas.sql` para criar antecipadamente os schemas `reservation_schema`, `orders_schema` e `payments_schema`. O `ReservationService` também garante a criação de `reservation_schema` automaticamente no startup.

### 1.1 Serviço `ReservationService` (Flávio)
- **+ Create -> GitHub Repo -> `flaviofilho001/Ingressos`**
- **Settings -> Config-as-code**: `services/ReservationService/railway.toml` (ou configure Dockerfile Path = `services/ReservationService/Dockerfile` e Healthcheck = `/health`)
- **Variables**:
  ```env
  ASPNETCORE_ENVIRONMENT=Production
  ASPNETCORE_URLS=http://+:8080
  DATABASE_URL=${{Postgres.DATABASE_URL}}
  POSTGRES_SCHEMA=reservation_schema
  REDIS_URL=${{Redis.REDIS_URL}}
  RABBITMQ_URL=${{RabbitMQ.RABBITMQ_URL}}
  TEST_API_KEY=kit-avaliacao
  ```

### 1.2 Serviço `ApiGateway` (Flávio)
- **+ Create -> GitHub Repo -> `flaviofilho001/Ingressos`**
- **Settings -> Config-as-code**: `services/ApiGateway/railway.toml`
- **Settings -> Networking**: clique em **Generate Domain** (ex.: `ingressos-gateway-production.up.railway.app`)
- **Variables** (usando rede privada interna do Railway):
  ```env
  ASPNETCORE_ENVIRONMENT=Production
  ASPNETCORE_URLS=http://+:8080
  Services__ReservationUrl=http://${{ReservationService.RAILWAY_PRIVATE_DOMAIN}}:8080
  Services__OrderSagaUrl=http://${{OrderSagaService.RAILWAY_PRIVATE_DOMAIN}}:8080
  Services__PaymentUrl=http://${{PaymentService.RAILWAY_PRIVATE_DOMAIN}}:8080
  ```
  *(Deixe `Services__OrderSagaUrl` e `Services__PaymentUrl` vazios até que os serviços do John estejam no ar.)*

---

## 2. Passo a Passo no Cloudflare (Borda, SSL e Rate Limit)

### Opção A — Com domínio próprio (ex.: `meudominio.com`)
1. Adicione o domínio no painel [dash.cloudflare.com](https://dash.cloudflare.com) e atualize os Nameservers no registrador.
2. Em **DNS -> Records**, crie os registros com **Proxy ativado (nuvem laranja)**:
   - `CNAME` `api` -> `<dominio-gateway>.up.railway.app`
   - `CNAME` `app` -> `<dominio-frontend>.up.railway.app`
3. No Railway (**Settings -> Networking -> Custom Domain**), cadastre `api.meudominio.com` no `ApiGateway` e `app.meudominio.com` no `Frontend`.
4. Em **SSL/TLS -> Overview**, selecione **Full (strict)** e habilite **Always Use HTTPS**.
5. Em **Security -> WAF -> Rate limiting rules**, configure proteção em `POST /reservas` retornando `429`. Se rodar testes de carga via nuvem, adicione exceção para o cabeçalho `X-Chave-Teste: kit-avaliacao`.

### Opção B — Sem domínio próprio (100% gratuito)
- Publique o Frontend no **Cloudflare Pages** (`*.pages.dev`) apontando `VITE_API_URL` para a URL pública do `ApiGateway` no Railway, ou crie um **Cloudflare Worker** (`*.workers.dev`) como proxy reverso na borda para o `ApiGateway`.

---

## 3. Contrato de Integração com os Serviços do John (`OrderSagaService` e `PaymentService`)

Para plugar os serviços da branch `John` sem ajustes manuais:

1. Referencie `services/Shared/Ingressos.Contracts/Ingressos.Contracts.csproj` (mesmo namespace `Ingressos.Contracts.Events` e `Ingressos.Contracts.Commands` no MassTransit).
2. **Eventos publicados pelo `ReservationService` (via Transactional Outbox):**
   - `SeatReservedEvent`
   - `SeatReservationConfirmedEvent`
   - `SeatReleasedEvent`
   - `SeatReservationExpiredEvent`
3. **Comandos consumidos pelo `ReservationService`:**
   - `ConfirmSeatReservationCommand(ReservaId, PaymentIdempotencyKey, ValorCobradoCentavos)` -> efetiva assentos como `vendido` e reserva como `confirmada`.
   - `ReleaseSeatCommand(ReservaId, Motivo)` -> compensação da SAGA; libera assentos para `disponivel` e marca reserva como `recusada`.
4. **Endpoints HTTP esperados pelo `ApiGateway`:**
   - `OrderSagaService`: `POST /reservas/{reserva_id}/pagamento` (header `Idempotency-Key`, body `{ metodo, simulacao }`, onde `simulacao` é `"aprovar"`, `"recusar"` ou `"atrasar"`) e `POST /_teste/reset`.
   - `PaymentService`: `POST /_teste/reset`, `POST /_teste/config` (recebe `{ ttl_reserva_segundos, atraso_pagamento_ms }`) e `GET /_teste/pagamentos?evento_id={id}` (devolve array ou `{ pagamentos_aprovados: [{ reserva_id, valor, idempotency_key }] }`).
5. **Rotas internas oferecidas pelo `ReservationService` para consulta síncrona:**
   - `GET /internal/reservas/{reserva_id}`
   - `GET /internal/config`

---

## 4. Execução Local e Validação com o Kit `esd-carga-tickets`

### Pré-requisitos no Windows
- Docker Desktop rodando
- k6 >= 0.54 (`winget install k6 --source winget`)
- Python 3.10+ e Git Bash

### Passo a passo
```bash
# 1. Subir os contêineres locais (Postgres, Redis, RabbitMQ, ReservationService e ApiGateway na porta 8080)
docker compose up -d --build

# 2. Conferir saúde do Gateway e ReservationService
curl http://localhost:8080/health
curl http://localhost:5001/health

# 3. Rodar todos os testes unitários e de integração contra o Postgres local
dotnet test Ingressos.sln --configuration Release --verbosity normal

# 4. Rodar o kit oficial de avaliação comparativa (no Git Bash, após integrar a branch John)
git clone git@github.com:rkulesza/esd-carga-tickets.git ../esd-carga-tickets
cd ../esd-carga-tickets
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json leve corrida
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json leve
```
