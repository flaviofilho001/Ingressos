# Guia de Implementação — Parte do John Victor (Branch `John`) — `[CONCLUÍDO]`

> **Status:** Todos os 4 entregáveis abaixo (`PaymentService`, `OrderSagaService`, integração completa no `docker-compose.yml` / `ApiGateway` e `Frontend SPA React 19`) foram implementados e validados com **`16/16` testes `xUnit`** e **`0` violações nos 6 cenários do perfil `padrao`** do kit oficial [`rkulesza/esd-carga-tickets`](https://github.com/rkulesza/esd-carga-tickets).

Este documento mantém o registro de escopo e contratos da frente de **John Victor** para a entrega do **Projeto 03 (`11/12/2026`)**.

---

## 1. O que já está pronto na `main` (Parte do Flávio)

Você **não** precisa mexer nisso — já está implementado, testado (`9/9` xUnit + cenário `expiracao` do k6 com `0` violações) e rodando via `docker compose up -d --build`:

- **`Ingressos.Contracts`** (`services/Shared/Ingressos.Contracts`): eventos e comandos AMQP compartilhados.
- **`ReservationService`** (`.NET 10`, porta `5001`): catálogo, `GET /eventos/{id}/assentos`, `POST /reservas` (com lock pessimista ordenado + idempotência 5x paralela + Outbox), `GET /reservas/{id}`, `ReservationExpirationWorker` (TTL dinâmico), consumidores `ConfirmSeatReservationConsumer` e `ReleaseSeatConsumer`, além de `/_teste/reset`, `/_teste/carga` (PostgreSQL `COPY` em ~720ms) e `/_teste/vendas`.
- **`ApiGateway`** (`.NET 10` + YARP, porta `8080`): ponto de entrada único já pronto para rotear `POST /reservas/{reserva_id}/pagamento` para o seu `OrderSagaService` e mesclar `pagamentos_aprovados` do seu `PaymentService` em `GET /_teste/vendas`.

---

## 2. O que falta o John implementar (4 entregáveis)

### Entregável 1 — `PaymentService` (`.NET 10`, schema `payments_schema`, porta `5003`)
Responsável pelo pagamento simulado com **Strategy Pattern** (ADR 005) e **idempotência de cobrança**.

1. **Strategy Pattern (`IPaymentStrategy`)** alinhado aos valores exatos de `simulacao` do `CONTRATO.md`:
   - `aprovar` (`ApprovedPaymentStrategy`): aprova imediatamente e retorna código de autorização.
   - `recusar` (`DeclinedPaymentStrategy`): recusa imediatamente (`402` / evento de recusa) sem registrar cobrança aprovada.
   - `atrasar` (`DelayedPaymentStrategy`): aguarda `atraso_pagamento_ms` (recebido em `POST /_teste/config` ou consultado em `GET http://reservation-service:8080/internal/config` — padrão `3000 ms`) e **aprova** (Atenção: no `CONTRATO.md`, `atrasar` **aprova** após o atraso!).
2. **Idempotência obrigatória (cenário `idempotencia` envia 5x em paralelo com a mesma `Idempotency-Key`!)**:
   - Criar índice `UNIQUE` em `pagamentos(idempotency_key)` e serializar chamadas paralelas com a mesma chave (via Redis lock ou `SemaphoreSlim` + fallback `23505`), garantindo **exatamente 1 cobrança aprovada** por `reserva_id` e devolvendo o mesmo resultado para todas as 5 chamadas paralelas!
   - Também checar se a reserva já foi paga antes (nunca gerar duas linhas em `pagamentos_aprovados` para o mesmo `reserva_id`).
3. **Rotas de teste obrigatórias para o `ApiGateway`:**
   - `POST /_teste/reset` -> limpa tabelas de pagamentos e chaves de idempotência (`200 OK`).
   - `POST /_teste/config` -> recebe `{ "ttl_reserva_segundos": 20, "atraso_pagamento_ms": 3000 }` e guarda `atraso_pagamento_ms` em memória/banco.
   - `GET /_teste/pagamentos?evento_id={id}` -> devolve lista JSON no formato exato do `CONTRATO.md`:
     ```json
     [
       { "reserva_id": "...", "valor": 30000, "idempotency_key": "C000001-p" }
     ]
     ```
     *(Atenção: `valor` precisa ser inteiro em centavos igual ao `valor_total` da reserva!)*
4. **Dockerfile**: `services/PaymentService/Dockerfile` + `GET /health`.

---

### Entregável 2 — `OrderSagaService` (`.NET 10`, schema `orders_schema`, porta `5002`)
Responsável pelo endpoint `POST /reservas/{reserva_id}/pagamento`, pela **SAGA Orquestrada** (MassTransit State Machine) e pela **compensação** em caso de recusa.

1. **Rota do contrato (`POST /reservas/{reserva_id}/pagamento`)**:
   - Cabeçalho obrigatório: `Idempotency-Key`.
   - Corpo: `{ "metodo": "pix", "simulacao": "aprovar" | "recusar" | "atrasar" }`.
   - Antes de cobrar, consultar o estado atual da reserva em `GET http://reservation-service:8080/internal/reservas/{reserva_id}`:
     - Se `404` -> responder `404`.
     - Se `status == "confirmada"` -> responder `200` `{ "reserva_id", "status": "confirmada", "valor_cobrado" }` (idempotência — sem cobrar de novo!).
     - Se `status` for `"expirada"`, `"recusada"` ou `"cancelada"` -> responder **`409 Conflict`** `{ "reserva_id", "status" }`.
   - Chamar o `PaymentService` repassando `reserva_id`, `evento_id`, `valor_total`, `simulacao` e `Idempotency-Key`.
   - **Se pagamento APROVADO:**
     - Publicar `ConfirmSeatReservationCommand(reservaId, idempotencyKey, valorTotal)` no RabbitMQ (usando `Ingressos.Contracts.Commands`) para o `ReservationService` marcar os assentos como `vendido` e a reserva como `confirmada`.
     - Responder **`202 Accepted`** (o kit `esd-carga-tickets` faz polling automático em `GET /reservas/{id}` até virar `confirmada`!) **OU** aguardar o evento `SeatReservationConfirmedEvent` e responder **`200 OK`** `{ "reserva_id", "status": "confirmada", "valor_cobrado": valorTotal }`.
     - *Atenção crítica (Invariante 7):* só responda `200 OK` depois que a reserva já estiver confirmada no `ReservationService` (ou responda `202 Accepted` para o k6 esperar via polling) — assim nenhuma venda confirmada ao cliente se perde!
   - **Se pagamento RECUSADO:**
     - **Compensação SAGA:** publicar `ReleaseSeatCommand(reservaId, "pagamento_recusado")` no RabbitMQ (usando `Ingressos.Contracts.Commands`). O `ReleaseSeatConsumer` do `ReservationService` já está pronto e libera os assentos automaticamente!
     - Responder **`402 Payment Required`** `{ "reserva_id", "status": "recusada" }` (ou `202 Accepted` se assíncrono).
2. **Rota de teste:** `POST /_teste/reset` -> limpa sagas/pedidos/chaves de idempotência (`200 OK`).
3. **Dockerfile**: `services/OrderSagaService/Dockerfile` + `GET /health`.

---

### Entregável 3 — Conectar os serviços no `docker-compose.yml` e no `ApiGateway`
No `docker-compose.yml`, adicionar os serviços `order-saga-service` (porta `5002:8080`) e `payment-service` (porta `5003:8080`) e preencher no `api-gateway`:
```yaml
Services__ReservationUrl: http://reservation-service:8080
Services__OrderSagaUrl: http://order-saga-service:8080
Services__PaymentUrl: http://payment-service:8080
```
Adicionar ambos os projetos na `Ingressos.sln` (o CI `.github/workflows/ci.yml` vai compilar e testar automaticamente!).

---

### Entregável 4 — Frontend SPA em React + TypeScript + Vite (`frontend/`)
Interface visual simples e funcional para a demonstração presencial (12–15 min):
- Listar eventos (`E1`–`E5`) e grade visual de assentos (`GET /eventos/{id}/assentos?setor={setor}`) colorida por status (`disponivel`, `reservado`, `vendido`).
- Selecionar 1 a 4 assentos, enviar `POST /reservas` com `Idempotency-Key` gerada (`crypto.randomUUID()`), exibir cronômetro regressivo baseado em `expira_em`.
- Painel de checkout com seletor de cenário (`aprovar`, `recusar`, `atrasar`) + botão de **"Simular duplo clique (mesma Idempotency-Key)"** chamando `POST /reservas/{id}/pagamento`.
- `frontend/Dockerfile` (multi-stage Node -> Nginx) + adicionar job de build do frontend no CI quando `frontend/package.json` existir.

---

## 3. Validação Final (depois do merge da branch `John`)

Rodar os 6 cenários do kit oficial no WSL e colar a tabela final do `comparativo.csv` em `docs/PLANO_E_RESULTADOS_TESTES.md` e no `README.md`:

```bash
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json leve
./executar.sh ../Ingressos/kit-avaliacao/grupo_02.json padrao
```

**Meta obrigatória:** `violacoes = 0` em todos os 6 cenários (`corrida`, `idempotencia`, `expiracao`, `compensacao`, `carga`, `pico`) e **`assentos_vendidos = 50`** na `corrida`.
