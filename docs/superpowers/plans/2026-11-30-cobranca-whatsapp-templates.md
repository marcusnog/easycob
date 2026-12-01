# Cobrança personalizada por WhatsApp — Plano de implementação

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Enviar mensagens de cobrança pelo WhatsApp com variáveis preenchidas por cliente/parcela, pela régua (por parcela, horário local) e manualmente (individual e em lote), sem enviar para quem não pode receber.

**Architecture:** Renderização pura em Core (`TemplateRenderer`, `CollectionSchedule`), montagem dos valores de cobrança numa camada de composição fora de `Modules/` (`EasyCob.Core.Composition`) para não quebrar o teste de arquitetura, elegibilidade reavaliada no worker imediatamente antes de chamar a Meta. API mínima em `MessagingEndpoints.cs`; web em `messages/` e `charges/`.

**Tech Stack:** .NET 10 minimal API + EF Core (Npgsql / InMemory nos testes), xUnit, Next.js 16 (App Router, server actions).

**Spec:** `docs/specs/cobranca-whatsapp-templates.md`

## Global Constraints

- Catálogo de campos exato: `cliente.nome`, `empresa.nome`, `cobranca.descricao`, `cobranca.saldo`, `parcela.numero`, `parcela.valor`, `parcela.vencimento`, `parcela.dias_atraso`; 0 a 10 campos por template.
- Moeda formatada com cultura `pt-BR` e `Tenant.Currency`; datas `dd/MM/yyyy`; `parcela.numero` como `n/total`.
- Régua: 09:00 no `Tenant.TimeZone`, gravado em UTC; agendamento no passado não é criado.
- Motivos de cancelamento exatos: `charge-paid`, `charge-cancelled`, `installment-paid`, `customer-archived`, `no-opt-in`, `opt-out`, `duplicate` (mesma parcela e template enviada nas últimas 24 h).
- `MessageStatus.Cancelled` acrescentado **ao final** do enum (valor 6).
- Janela de duplicidade manual: 24 h; lote: até 200 cobranças; espaçamento `Messaging:BulkSpacingSeconds` (padrão 2).
- Papéis: template/regra Owner/Admin; envio manual Owner/Admin/Finance/Collector; lote Owner/Admin/Finance.
- `TreatWarningsAsErrors`; `dotnet format --verify-no-changes --no-restore` limpo; testes `Method_Scenario_Result`; comentários e textos em pt-BR.
- Valores renderizados nunca em logs (MSG-011).

## Review Focus

1. Mensagens antigas (sem `InstallmentId`, template sem campos) continuam sendo enviadas sem `components` — teste na Task 5.
2. Pagamento parcial que não cobre a parcela 1 inteira não a considera quitada — teste na Task 1.
3. Opt-out depois do agendamento cancela com `opt-out`, sem chamar a Meta — teste na Task 5.
4. Envio manual com `installmentId` de outra cobrança é rejeitado com 400 — teste na Task 6.
5. Fuso com horário de verão (`America/New_York`) agenda 09:00 local nas duas épocas do ano — teste na Task 4.

---

### Task 1: Renderização de templates e quitação de parcela (Core, puro)

**Files:**
- Create: `apps/api/EasyCob.Core/Modules/Messaging/TemplateRenderer.cs`
- Modify: `apps/api/EasyCob.Core/Modules/Billing/InstallmentSchedule.cs`
- Test: `tests/integration/TemplateRendererTests.cs`

**Interfaces:**
- Produces:
  - `public static class TemplateFields { public static IReadOnlyList<string> All { get; } }` (catálogo na ordem da Global Constraints)
  - `TemplateRenderer.Validate(IReadOnlyList<string> parameters, string? bodyPreview) -> string? /* erro em pt-BR ou null */`
  - `TemplateRenderer.Render(IReadOnlyList<string> parameters, IReadOnlyDictionary<string, string> values) -> IReadOnlyList<string>`
  - `TemplateRenderer.Preview(string bodyPreview, IReadOnlyList<string> rendered) -> string`
  - `TemplateRenderer.Money(decimal value, string currency) -> string`, `TemplateRenderer.Date(DateOnly value) -> string`
  - `InstallmentSchedule.IsSettled(IReadOnlyList<decimal> amountsInOrder, int number, decimal totalPaid) -> bool`

- [ ] **Step 1: Testes que falham**
  - `Validate_UnknownField_ReturnsError` (`["cliente.cpf"]` → não nulo)
  - `Validate_ElevenFields_ReturnsError`
  - `Validate_PreviewPlaceholderCountMismatch_ReturnsError` (`"Olá {{1}}"` com 2 campos)
  - `Render_MappedFields_ReturnsValuesInOrder` (`["cliente.nome","parcela.valor"]` → `["Maria","R$ 200,00"]`)
  - `Preview_FillsPlaceholders` (`"Olá {{1}}, valor {{2}}"` → `"Olá Maria, valor R$ 200,00"`)
  - `Money_Brl_UsesPtBrFormat` (`1250m,"BRL"` → `"R$ 1.250,00"`), `Money_Usd_UsesPtBrFormat` (`10m,"USD"` → `"US$ 10,00"`)
  - `IsSettled_PartialPaymentBelowFirst_ReturnsFalse` (`[200,200,200]`, n=1, pago 150 → false); `IsSettled_CoversTwo_ReturnsTrueForSecond` (pago 400, n=2 → true)
- [ ] **Step 2:** `dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~TemplateRendererTests` → FAIL (não compila).
- [ ] **Step 3:** Implementar. Placeholders por regex `\{\{(\d+)\}\}`; quantidade = maior índice. Moeda via `CultureInfo("pt-BR")` com `NumberFormatInfo.CurrencySymbol` vindo de `RegionInfo` do código ISO (fallback: o próprio código).
- [ ] **Step 4:** Mesmo comando → PASS; `dotnet test tests/architecture` → PASS.
- [ ] **Step 5:** `git commit -m "feat(messaging): renderizar variáveis de template"`

### Task 2: Modelo de dados e migração

**Files:**
- Modify: `apps/api/EasyCob.Core/Modules/Messaging/Entities.cs`, `apps/api/EasyCob.Core/Data/EasyCobDbContext.cs`
- Create: migração `TemplateParametersAndMessageOrigin` em `apps/api/EasyCob.Core/Data/Migrations/`

**Interfaces:**
- Produces:
  - `MessageTemplate.Parameters : List<string>` (coleção primitiva, padrão vazia), `MessageTemplate.BodyPreview : string?` (máx. 1024)
  - `Message.InstallmentId : Guid?`, `Message.CollectionRuleId : Guid?`, `Message.Origin : MessageOrigin`, `Message.RenderedParameters : List<string>?`, `Message.CancelReason : string?` (máx. 32), `Message.IdempotencyKey : string?` (máx. 64)
  - `public enum MessageOrigin { Rule, Manual, Bulk }`; `MessageStatus.Cancelled`
  - Índices únicos: `(TenantId, InstallmentId, CollectionRuleId)` filtrado `collection_rule_id IS NOT NULL AND installment_id IS NOT NULL`; `(TenantId, IdempotencyKey)` filtrado `idempotency_key IS NOT NULL`.
  - FK composta `(TenantId, InstallmentId)` → `installments`.

- [ ] **Step 1:** Alterar entidades e `OnModelCreating` seguindo o padrão das FKs compostas existentes.
- [ ] **Step 2:** `dotnet tool run dotnet-ef migrations add TemplateParametersAndMessageOrigin --project apps/api/EasyCob.Core`; revisar que só adiciona colunas anuláveis/defaults (DAT-001) e que `Parameters` tem default `{}`.
- [ ] **Step 3:** `dotnet build` e `dotnet test` → tudo PASS (nenhum comportamento muda).
- [ ] **Step 4:** `git commit -m "feat(messaging): adicionar parâmetros de template e origem da mensagem"`

### Task 3: API de templates com campos

**Files:**
- Modify: `apps/api/Endpoints/MessagingEndpoints.cs`
- Test: `tests/integration/BackendApiTests.cs`

**Interfaces:**
- Consumes: `TemplateRenderer.Validate`, `TemplateFields.All`
- Produces: `TemplateRequest(string Name, string MetaTemplateId, string Language, List<string>? Parameters, string? BodyPreview)`; `GET /message-templates` devolve `parameters` e `bodyPreview`; `GET /message-templates/fields` devolve `TemplateFields.All`.

- [ ] **Step 1: Testes que falham**
  - `MessageTemplate_WithFields_PersistsParametersAndPreview` (POST com `["cliente.nome","parcela.valor"]` e `"Olá {{1}}, {{2}}"` → 201; GET contém os dois)
  - `MessageTemplate_UnknownField_IsBadRequest` (`["cliente.cpf"]` → 400)
  - `MessageTemplate_FieldsCatalog_ReturnsEightFields`
- [ ] **Step 2:** `--filter FullyQualifiedName~MessageTemplate_` → FAIL.
- [ ] **Step 3:** Validar com `TemplateRenderer.Validate` (400 `ValidationProblem` chave `parameters`); campos ausentes = lista vazia.
- [ ] **Step 4:** Mesmo filtro → PASS.
- [ ] **Step 5:** `git commit -m "feat(messaging): cadastrar campos e texto de referência do template"`

### Task 4: Régua por parcela no horário local

**Files:**
- Create: `apps/api/EasyCob.Core/Modules/Messaging/CollectionSchedule.cs`
- Modify: `apps/api/Endpoints/BillingEndpoints.cs:58-79`
- Test: `tests/integration/CollectionScheduleTests.cs`, `tests/integration/BackendApiTests.cs`

**Interfaces:**
- Produces: `CollectionSchedule.ScheduledAt(DateOnly dueDate, int daysOffset, TimeZoneInfo zone) -> DateTimeOffset` (09:00 local → UTC)

- [ ] **Step 1: Testes que falham**
  - `ScheduledAt_SaoPaulo_ReturnsNineLocal` (`2027-01-10`, -3 → `2027-01-07T12:00:00Z`)
  - `ScheduledAt_NewYorkAcrossDst_ReturnsNineLocal` (`2027-01-15`,0 → `14:00Z`; `2027-07-15`,0 → `13:00Z`)
  - `ChargeCreate_ThreeInstallmentsOneRule_SchedulesOneMessagePerInstallment` (tenant `America/Sao_Paulo`, contato com opt-in, regra -3, 3 parcelas a partir de hoje+30 → 3 mensagens, `InstallmentId` distintos, `Origin == Rule`, `CollectionRuleId` preenchido)
  - `ChargeCreate_PastSchedule_IsNotCreated` (1º vencimento ontem, regra -3 → 0 mensagens para a parcela 1)
- [ ] **Step 2:** `--filter "FullyQualifiedName~CollectionSchedule|FullyQualifiedName~ChargeCreate_"` → FAIL.
- [ ] **Step 3:** Em `BillingEndpoints`, carregar o `TimeZoneInfo` do tenant e iterar parcelas × regras ativas, pulando `ScheduledAt <= agora`.
- [ ] **Step 4:** Mesmo filtro → PASS; `dotnet test` completo → PASS.
- [ ] **Step 5:** `git commit -m "feat(billing): agendar régua por parcela no fuso do tenant"`

### Task 5: Elegibilidade e parâmetros no dispatcher

**Files:**
- Create: `apps/api/EasyCob.Core/Composition/ChargeMessageContext.cs`, `apps/worker/WhatsAppPayload.cs`
- Modify: `apps/worker/WhatsAppDispatcher.cs`
- Test: `tests/integration/WhatsAppDispatcherTests.cs`

**Interfaces:**
- Consumes: `TemplateRenderer.*`, `InstallmentSchedule.IsSettled`
- Produces:
  - `public sealed record ChargeMessageContext(string? IneligibleReason, IReadOnlyDictionary<string, string> Values, Guid? InstallmentId)`
  - `ChargeMessageContext.LoadAsync(EasyCobDbContext db, Guid tenantId, Guid chargeId, Guid? installmentId, DateOnly today, CancellationToken ct) -> Task<ChargeMessageContext?>` (null = cobrança inexistente; usa `IgnoreQueryFilters` + `tenantId` explícito; `installmentId` nulo → parcela em aberto mais antiga)
  - `WhatsAppPayload.Build(string recipient, MessageTemplate template, IReadOnlyList<string> parameters) -> object`
  - `WhatsAppDispatcher.PrepareAsync(EasyCobDbContext db, Message message, DateTimeOffset now, CancellationToken ct) -> Task<IReadOnlyList<string>?>` (null = cancelada; grava `Cancelled`/`CancelReason`)

- [ ] **Step 1: Testes que falham** (padrão de `OverdueUpdaterTests`: InMemory + `TenantContext`)
  - `Prepare_InstallmentPaid_CancelsWithInstallmentPaid`
  - `Prepare_ChargeCancelled_CancelsWithChargeCancelled`
  - `Prepare_ContactOptedOutAfterScheduling_CancelsWithOptOut`
  - `Prepare_ArchivedCustomer_CancelsWithCustomerArchived`
  - `Prepare_EligibleMessage_RendersAndStoresParameters` (`["Maria","R$ 200,00","10/01/2027"]` em `RenderedParameters`)
  - `Prepare_LegacyMessageWithoutInstallmentOrFields_ReturnsEmptyParameters`
  - `Payload_WithParameters_SerializesBodyComponent` (JSON contém `components[0].type == "body"` e os 3 textos); `Payload_WithoutParameters_OmitsComponents`
- [ ] **Step 2:** `--filter FullyQualifiedName~WhatsAppDispatcherTests` → FAIL.
- [ ] **Step 3:** `Send` passa a chamar `PrepareAsync`; se nulo, salva e retorna sem HTTP; senão usa `WhatsAppPayload.Build`. Data civil "hoje" via `Tenant.TimeZone`. Logs só com IDs.
- [ ] **Step 4:** Mesmo filtro → PASS; `dotnet test tests/architecture` → PASS.
- [ ] **Step 5:** `git commit -m "feat(worker): reavaliar elegibilidade e enviar parâmetros do template"`

### Task 6: Envio manual e pré-visualização

**Files:**
- Modify: `apps/api/Endpoints/MessagingEndpoints.cs`
- Test: `tests/integration/BackendApiTests.cs`

**Interfaces:**
- Consumes: `ChargeMessageContext.LoadAsync`, `TemplateRenderer.Render/Preview`
- Produces:
  - `POST /messages/preview` `ManualMessageRequest(Guid ChargeId, Guid MessageTemplateId, Guid? InstallmentId)` → `{ installmentId, parameters: [{ field, value }], text? , ineligibleReason? }`
  - `POST /messages/manual` mesmo corpo + header opcional `Idempotency-Key` → 202 `{ id }`; 409 duplicidade; 422 `{ reason }` inelegível.

- [ ] **Step 1: Testes que falham**
  - `ManualMessage_EligibleCharge_SchedulesNowWithManualOrigin` (Collector → 202, `Origin == Manual`, auditoria `message.manual-sent`)
  - `ManualMessage_RepeatedWithin24h_IsConflict`
  - `ManualMessage_SameIdempotencyKey_ReturnsSameMessage`
  - `ManualMessage_InstallmentFromOtherCharge_IsBadRequest`
  - `ManualMessage_ContactWithoutOptIn_IsUnprocessable` (`reason == "no-opt-in"`)
  - `ManualMessage_Viewer_IsForbidden`
  - `MessagePreview_WithBodyPreview_ReturnsFilledText`
- [ ] **Step 2:** `--filter "FullyQualifiedName~ManualMessage_|FullyQualifiedName~MessagePreview_"` → FAIL.
- [ ] **Step 3:** Implementar; duplicidade conforme MSG-023; criar `Conversation` se não existir (mesmo padrão de `BillingEndpoints`).
- [ ] **Step 4:** Mesmo filtro → PASS.
- [ ] **Step 5:** `git commit -m "feat(messaging): envio manual de cobrança com pré-visualização"`

### Task 7: Envio em lote

**Files:**
- Modify: `apps/api/Endpoints/MessagingEndpoints.cs`, `apps/api/appsettings.json` (`Messaging:BulkSpacingSeconds: 2`)
- Test: `tests/integration/BackendApiTests.cs`

**Interfaces:**
- Produces: `POST /messages/bulk` `BulkMessageRequest(Guid MessageTemplateId, List<Guid> ChargeIds)` → 200 `[{ chargeId, result: "scheduled"|"skipped"|"invalid", reason? , messageId? }]`

- [ ] **Step 1: Testes que falham**
  - `BulkMessage_MixedCharges_ReportsPerCharge` (3 em atraso, 1 sem opt-in → 2 `scheduled`, 1 `skipped`/`no-opt-in`; `ScheduledAt` espaçados ≥ 2 s; `Origin == Bulk`)
  - `BulkMessage_NonOverdueCharge_IsInvalid`
  - `BulkMessage_MoreThan200_IsBadRequest`
  - `BulkMessage_Collector_IsForbidden`
- [ ] **Step 2:** `--filter FullyQualifiedName~BulkMessage_` → FAIL.
- [ ] **Step 3:** Reutilizar a lógica da Task 6 extraída para um método privado `TryScheduleAsync`; uma auditoria `message.bulk-sent` com a contagem.
- [ ] **Step 4:** Mesmo filtro → PASS; `dotnet test` → PASS; `dotnet format --verify-no-changes --no-restore` → sem saída.
- [ ] **Step 5:** `git commit -m "feat(messaging): envio de cobrança em lote"`

### Task 8: Web — templates e lista de mensagens (WEB-011, WEB-014)

**Files:**
- Modify: `apps/web/src/app/(dashboard)/messages/config-forms.tsx`, `.../messages/actions.ts`, `.../messages/page.tsx`
- Modify (API, para WEB-014): `GET /messages` passa a devolver `installmentId`, `templateName`, `templateVersion`, `origin`, `cancelReason`

Leia `apps/web/AGENTS.md` e `node_modules/next/dist/docs/` antes de escrever.

- [ ] **Step 1:** Formulário de template: lista ordenada de campos (select do catálogo `/message-templates/fields`, adicionar/remover/reordenar, rótulos `{{1}}`, `{{2}}`…) e textarea "Texto aprovado (referência)". Enviar `parameters` como JSON no FormData.
- [ ] **Step 2:** Tabela de mensagens com colunas origem, template·versão, parcela e motivo; status `Cancelled` exibido como "Cancelada".
- [ ] **Step 3:** `npm --prefix apps/web run lint` e `npm --prefix apps/web run typecheck` → sem erros; `dotnet test --filter FullyQualifiedName~Messages_` cobre o novo formato do GET (adicionar `Messages_List_IncludesOriginAndTemplate`).
- [ ] **Step 4:** Verificação manual em `http://localhost:3001/messages` (cadastro com campos, 320 px, teclado).
- [ ] **Step 5:** `git commit -m "feat(web): campos de template e detalhes de mensagens"`

### Task 9: Web — enviar cobrança individual e em lote (WEB-012, WEB-013)

**Files:**
- Create: `apps/web/src/app/(dashboard)/charges/whatsapp-send.tsx`, `.../charges/bulk-send.tsx`
- Modify: `apps/web/src/app/(dashboard)/charges/page.tsx`, `.../charges/actions.ts` (ou `payment-actions.ts`, seguindo o padrão)

- [ ] **Step 1:** Na cobrança selecionada: "Enviar por WhatsApp" → escolher template e parcela → chamar `/messages/preview` → mostrar texto/variáveis → "Confirmar envio" (`/messages/manual` com `Idempotency-Key` gerado no form). Botão desabilitado com explicação se `ineligibleReason`.
- [ ] **Step 2:** Filtro "Em atraso" com checkboxes e "Enviar cobrança em lote" (Owner/Admin/Finance), exibindo o resultado por cobrança.
- [ ] **Step 3:** Mensagens de erro anunciadas (`role="alert"`) para 409/422/403, em pt-BR.
- [ ] **Step 4:** `lint` + `typecheck` sem erros; verificação manual em `/charges` (individual, duplo clique, lote com cliente sem opt-in).
- [ ] **Step 5:** `git commit -m "feat(web): envio de cobrança por WhatsApp individual e em lote"`

### Task 10: Documentação e validação ponta a ponta

**Files:**
- Modify: `docs/specs/README.md` (seção 5: referência aos MSG-012…027 e WEB-011…WEB-014), `PLANEJAMENTO.md` (acompanhamento: o que foi validado e pendências reais)

- [ ] **Step 1:** Atualizar documentos.
- [ ] **Step 2:** Em ambiente com `WhatsApp__Enabled=true` e número de teste da Meta: cadastrar template aprovado com 3 variáveis, enviar manualmente para um número de teste e confirmar recebimento com os valores e transição Sent → Delivered via webhook. Registrar resultado no `PLANEJAMENTO.md`; se não houver número de teste, registrar como pendência (não marcar como validado).
- [ ] **Step 3:** `git commit -m "docs: especificação e acompanhamento da cobrança por WhatsApp"`
