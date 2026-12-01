# Produtos e assinaturas recorrentes — plano de implementação

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** cadastrar produtos, vincular cliente e produto como assinatura mensal e fazer o worker emitir a cobrança de cada ciclo, 5 dias antes do vencimento, alimentando a régua de WhatsApp existente.

**Architecture:** entidades `Product` e `Subscription` em `Modules/Billing`; a emissão de cobrança sai do endpoint para `Composition/ChargeIssuer`, compartilhado com o worker; um `SubscriptionBiller` de hora em hora, por tenant, emite os ciclos vencidos com índice único por ciclo como garantia de idempotência.

**Tech Stack:** .NET 10 (ASP.NET Core minimal API, EF Core 10 + Npgsql, xUnit com EF InMemory), PostgreSQL, Next.js 16 App Router, TypeScript.

**Spec:** [docs/superpowers/specs/2026-12-01-produtos-assinaturas-design.md](../specs/2026-12-01-produtos-assinaturas-design.md) (aprovado em 01/12/2026 com `LeadDays = 5`)

## Global Constraints

- Dinheiro: `decimal(18,2)`, arredondamento `MidpointRounding.AwayFromZero` (BIL-002).
- Datas civis de negócio pelo `Tenant.TimeZone`; instantes em UTC (DAT-003).
- Vencimento de 1 a 31 com ajuste ao último dia do mês (BIL-004).
- `LeadDays = 5`: cobrança emitida quando `hoje >= NextDueDate - 5`.
- Escrita de produto e assinatura: `Owner`, `Admin`, `Finance`. Arquivar produto: `Owner`, `Admin`.
- Todo endpoint filtra pelo tenant atual; `tenant_id` nunca vem do corpo (TEN-001, TEN-003).
- `TreatWarningsAsErrors=true`: um warning quebra o build.
- Migration apenas aditiva (DAT-001).
- Sem commit sem autorização explícita do usuário (AGENTS.md). Os passos "Commit" abaixo executam só quando houver essa autorização.

## Review Focus

1. **Dia 31 em mês curto:** assinatura com dia 31 cobra em 28/29 de fevereiro e volta a 31 em março. Testa-se na Task 1.
2. **Worker parado por vários ciclos:** cada ciclo perdido vira uma cobrança, com o vencimento original, sem duplicar. Testa-se na Task 4.
3. **Cliente arquivado com assinatura ativa:** o job não emite cobrança e não avança o ciclo, como o endpoint de cobrança manual faz com cliente arquivado. Testa-se na Task 4.
4. **Retomada após pausa longa:** retomar não cobra os ciclos do período pausado. Testa-se na Task 6.
5. **Virada do dia no fuso do tenant:** às 23:30 de São Paulo (02:30 UTC do dia seguinte), `hoje` é a data de São Paulo. Testa-se na Task 4.

---

### Task 1: Regras de ciclo e entidades

**Files:**
- Create: `apps/api/EasyCob.Core/Modules/Billing/SubscriptionCycle.cs`
- Modify: `apps/api/EasyCob.Core/Modules/Billing/Entities.cs` (acrescentar `Product`, `Subscription`, `SubscriptionStatus`; `Charge` ganha `SubscriptionId` e `PeriodDate`)
- Test: `tests/integration/SubscriptionCycleTests.cs`

**Interfaces:**
- Produces: `SubscriptionCycle.LeadDays` (`const int = 5`); `SubscriptionCycle.Next(DateOnly nextDueDate, int dayOfMonth) -> DateOnly`; `SubscriptionCycle.IsIssuable(DateOnly nextDueDate, DateOnly today) -> bool` (true quando `today >= nextDueDate.AddDays(-LeadDays)`).
- Produces entidades: `Product { Guid Id, Guid TenantId, string Name, string? Description, decimal UnitPrice, DateTimeOffset CreatedAt, DateTimeOffset? ArchivedAt }`; `Subscription { Guid Id, Guid TenantId, Guid CustomerId, Guid ProductId, string Description, decimal Amount, int DayOfMonth, DateOnly NextDueDate, DateOnly? EndDate, SubscriptionStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? CancelledAt }`; `enum SubscriptionStatus { Active, Paused, Cancelled, Finished }`.
- Produces em `Charge`: `Guid? SubscriptionId`, `DateOnly? PeriodDate`.

- [ ] **Step 1: Escrever os testes que falham**

```csharp
[Fact] public void Next_Day31FromJanuary_ReturnsLastDayOfFebruary()  // Next(2027-01-31, 31) == 2027-02-28
[Fact] public void Next_Day31FromFebruary_ReturnsMarch31()           // Next(2027-02-28, 31) == 2027-03-31
[Fact] public void Next_LeapYear_ReturnsFebruary29()                 // Next(2028-01-29, 29) == 2028-02-29
[Fact] public void Next_Day10_KeepsDayAcrossMonths()                 // Next(2026-12-10, 10) == 2027-01-10
[Fact] public void IsIssuable_FiveDaysBeforeDue_ReturnsTrue()        // IsIssuable(2027-01-10, 2027-01-05) == true
[Fact] public void IsIssuable_SixDaysBeforeDue_ReturnsFalse()        // IsIssuable(2027-01-10, 2027-01-04) == false
```

- [ ] **Step 2: Rodar e confirmar a falha**

Run: `dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~SubscriptionCycleTests`
Expected: FAIL, `SubscriptionCycle` não existe.

- [ ] **Step 3: Implementar**

`SubscriptionCycle` é `static class` em `EasyCob.Core.Modules.Billing`. `Next` usa o primeiro dia do mês de `nextDueDate` mais um mês, com `day = Math.Min(dayOfMonth, DateTime.DaysInMonth(...))`, para não derivar do dia já ajustado. Acrescentar as entidades listadas em `Entities.cs`.

- [ ] **Step 4: Rodar e confirmar que passam**

Run: o mesmo comando do Step 2. Expected: PASS.

- [ ] **Step 5: Commit** (somente com autorização)

```bash
git add apps/api/EasyCob.Core/Modules/Billing tests/integration/SubscriptionCycleTests.cs
git commit -m "feat(billing): regras de ciclo e entidades de produto e assinatura"
```

---

### Task 2: Mapeamento EF e migration

**Files:**
- Modify: `apps/api/EasyCob.Core/Data/EasyCobDbContext.cs`
- Create: migration gerada em `apps/api/EasyCob.Core/Data/Migrations/` (nome `ProductsAndSubscriptions`)
- Test: `tests/architecture/ModuleBoundaryTests.cs` (existente, deve continuar verde); `tests/integration/SubscriptionMappingTests.cs`

**Interfaces:**
- Consumes: entidades da Task 1.
- Produces: `DbSet<Product> Products`, `DbSet<Subscription> Subscriptions`.

- [ ] **Step 1: Escrever o teste que falha**

```csharp
[Fact] public void Model_ProductsAndSubscriptions_HaveTenantQueryFiltersAndAlternateKeys()
// Para Product e Subscription: o modelo tem QueryFilter do tenant e alternate key (TenantId, Id).
// Para Charge: FK composta (TenantId, SubscriptionId) -> Subscription (Restrict)
// e índice único (TenantId, SubscriptionId, PeriodDate) com filtro subscription_id IS NOT NULL.
```

- [ ] **Step 2: Rodar e confirmar a falha**

Run: `dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~SubscriptionMappingTests`
Expected: FAIL.

- [ ] **Step 3: Implementar**

Em `OnModelCreating`, seguir o padrão existente: query filter, `HasOne<Tenant>` com `Restrict`, `HasAlternateKey` para `Product` e `Subscription`, FKs compostas (`Subscription→Customer` e `Subscription→Product` com `Restrict`; `Charge→Subscription` com `Restrict`). Índice único de ciclo com `HasFilter("subscription_id IS NOT NULL")`. Índice `(TenantId, Status, NextDueDate)` em `Subscription` para o job.

Gerar a migration: `dotnet tool run dotnet-ef migrations add ProductsAndSubscriptions --project apps/api/EasyCob.Core`. Conferir que o `Up` só cria tabelas e adiciona colunas nulas. O `Down` remove as colunas e tabelas.

- [ ] **Step 4: Rodar e confirmar que passa**

Run: `dotnet build` e o teste do Step 2. Expected: build sem warnings, teste PASS.

- [ ] **Step 5: Commit** (somente com autorização)

```bash
git add apps/api/EasyCob.Core/Data
git commit -m "feat(billing): mapeia produtos e assinaturas com migration aditiva"
```

Pendência declarada: o índice único não é exercitado pelo InMemory (que não impõe índices únicos). A garantia real fica para teste de integração com PostgreSQL.

---

### Task 3: Extrair `ChargeIssuer`

**Files:**
- Create: `apps/api/EasyCob.Core/Composition/ChargeIssuer.cs`
- Modify: `apps/api/Endpoints/BillingEndpoints.cs` (o `POST /charges` passa a chamar `ChargeIssuer`)
- Test: regressão de `tests/integration/BackendApiTests.cs` e `tests/integration/CollectionScheduleTests.cs`

**Interfaces:**
- Produces: `public sealed record ChargeDraft(Guid CustomerId, string Description, decimal Amount, DateOnly FirstDueDate, int Installments, Guid? SubscriptionId = null, DateOnly? PeriodDate = null)`.
- Produces: `public static class ChargeIssuer { public static async Task<Charge> StageAsync(EasyCobDbContext db, Guid tenantId, ChargeDraft draft, DateTimeOffset now, CancellationToken ct); }` — adiciona ao contexto a `Charge`, as parcelas, as mensagens da régua (com `Origin = Rule`, destinatário de `MessageRecipient`, `ScheduledAt` futuro) e o evento `billing.charge-created.v1`. **Não** chama `SaveChanges` nem auditoria: quem chama decide.
- Comportamento preservado: `POST /charges` continua validando, arredondando e respondendo igual.

- [ ] **Step 1: Escrever teste de caracterização antes de mover o código**

Cobrir o `POST /charges` atual com uma cobrança parcelada e cliente com opt-in: 3 parcelas, mensagens agendadas por regra, evento na outbox. Deve passar antes e depois da extração.

- [ ] **Step 2: Rodar e confirmar que passa (linha de base)**

Run: `dotnet test tests/integration/EasyCob.IntegrationTests.csproj`. Expected: PASS.

- [ ] **Step 3: Extrair**

Mover o trecho de criação de `Charge`, parcelas, conversa, mensagens e evento para `ChargeIssuer.StageAsync`. O endpoint fica com validação, chamada e auditoria. Para o `ScheduledAt`, o fuso vem de `Tenant.TimeZone` lido dentro do serviço.

- [ ] **Step 4: Rodar a suíte inteira**

Run: `dotnet test`. Expected: PASS, mesmo número de testes de antes.

- [ ] **Step 5: Commit** (somente com autorização)

```bash
git add apps/api/EasyCob.Core/Composition apps/api/Endpoints/BillingEndpoints.cs
git commit -m "refactor(billing): extrai emissão de cobrança para ChargeIssuer"
```

---

### Task 4: `SubscriptionBiller` no worker

**Files:**
- Create: `apps/worker/SubscriptionBiller.cs`
- Modify: `apps/worker/Program.cs` (registrar `AddHostedService<SubscriptionBiller>()`)
- Test: `tests/integration/SubscriptionBillerTests.cs`

**Interfaces:**
- Consumes: `SubscriptionCycle` (Task 1), `ChargeIssuer.StageAsync` (Task 3), `EasyCobDbContext`.
- Produces: `public sealed class SubscriptionBiller(IServiceScopeFactory, ILogger<SubscriptionBiller>) : BackgroundService` com `public Task RunAsync(DateTimeOffset now, CancellationToken ct = default)` (o `ExecuteAsync` chama `RunAsync(DateTimeOffset.UtcNow)` a cada hora, como `OverdueUpdater`).

Algoritmo por tenant (escopo próprio, `TenantContext.TenantId` definido, `today` pela data civil do tenant):

1. Carrega assinaturas `Status = Active` com `IsIssuable(NextDueDate, today)`.
2. Para cada assinatura:
   - se o cliente estiver arquivado, pula sem alterar nada (Review Focus 3);
   - enquanto `Status == Active && IsIssuable(NextDueDate, today)`:
     - `ChargeIssuer.StageAsync(new ChargeDraft(CustomerId, Description, Amount, NextDueDate, 1, subscription.Id, NextDueDate), now, ct)`;
     - `NextDueDate = SubscriptionCycle.Next(NextDueDate, DayOfMonth)`;
     - se `EndDate` existe e `NextDueDate > EndDate`, `Status = Finished`;
   - um `SaveChangesAsync` por assinatura (uma transação implícita do EF).
3. Se o `SaveChangesAsync` falhar por índice único (`DbUpdateException` de ciclo já existente), limpa o `ChangeTracker` e segue para a próxima assinatura. Registrar `LogInformation`, não erro.
4. Auditoria: `AuditEvent` com `ActorId = "sistema"`, `Action = "subscription.charge-generated"`, `EntityType = nameof(Subscription)`, `EntityId = subscription.Id`.

- [ ] **Step 1: Escrever os testes que falham**

```csharp
[Fact] public async Task Run_TwiceSameDay_CreatesOneChargePerCycle()
[Fact] public async Task Run_PausedAndCancelled_CreatesNothing()
[Fact] public async Task Run_MissedCycles_CreatesOneChargePerCycleWithOriginalDueDate()
// NextDueDate = 2027-01-10, now em 2027-04-01 -> cobranças com vencimento 10/01, 10/02 e 10/03 (3 cobranças; 10/04 só é emitido a partir de 05/04); NextDueDate final = 2027-04-10
[Fact] public async Task Run_ArchivedCustomer_LeavesSubscriptionUntouched()
[Fact] public async Task Run_EndDatePassed_NoChargeAfterEndAndStatusFinished()
[Fact] public async Task Run_SaoPauloLateEvening_UsesTenantDate()
// now = 2027-01-05T02:30Z (= 2027-01-04 23:30 em São Paulo) com NextDueDate 2027-01-09 (IsIssuable(01-09, 01-04) = true) e NextDueDate 2027-01-10 (false para 01-04, true para 01-05)
[Fact] public async Task Run_DifferentTenants_ProcessesEachInOwnScope()
```

- [ ] **Step 2: Rodar e confirmar a falha**

Run: `dotnet test tests/integration/EasyCob.IntegrationTests.csproj --filter FullyQualifiedName~SubscriptionBillerTests`. Expected: FAIL.

- [ ] **Step 3: Implementar** conforme o algoritmo acima, copiando o padrão de escopo por tenant de `OverdueUpdater` (linhas 25 a 39). Usar `SaveChangesAsync` por assinatura, sem `BeginTransaction` explícito (o InMemory do teste ignora transações).

- [ ] **Step 4: Rodar e confirmar que passam**

Run: o comando do Step 2 e depois `dotnet test`. Expected: PASS.

- [ ] **Step 5: Commit** (somente com autorização)

```bash
git add apps/worker tests/integration/SubscriptionBillerTests.cs
git commit -m "feat(worker): emite cobranças de assinaturas por ciclo"
```

Pendência declarada: a concorrência real entre réplicas do worker depende do índice único no PostgreSQL. Testar em integração real.

---

### Task 5: API de produtos

**Files:**
- Modify: `apps/api/Endpoints/BillingEndpoints.cs`
- Test: `tests/integration/ProductsApiTests.cs`

**Interfaces:**
- Produces rotas (`[RequireAuthorization]` no grupo; papéis indicados):
  - `GET /products?search&page` (todos): omite arquivados; 50 por página; busca por nome.
  - `POST /products` (Owner, Admin, Finance): body `ProductRequest(string Name, string? Description, decimal UnitPrice)`; 201 com `Location`.
  - `PUT /products/{id:guid}` (Owner, Admin, Finance): 204; 404 se não existir ou estiver arquivado.
  - `DELETE /products/{id:guid}` (Owner, Admin): arquiva; 204.
- Validação: nome obrigatório até 120; descrição até 500; preço > 0 após arredondar; erros em `ValidationProblem` por campo (API-002).
- Auditoria: `product.created`, `product.updated`, `product.archived`.

- [ ] **Step 1: Escrever testes que falham** (com o padrão de `BackendApiTests` e `EasyCobApiFactory`)

```csharp
[Fact] public async Task CreateProduct_ValidRequest_Returns201()
[Fact] public async Task CreateProduct_ZeroPrice_ReturnsValidationProblemOnUnitPrice()
[Fact] public async Task CreateProduct_Viewer_IsForbidden()
[Fact] public async Task ArchiveProduct_Finance_IsForbiddenAndAdmin_Returns204AndHidesFromList()
[Fact] public async Task GetProduct_OtherTenant_ReturnsNotFound()
```

- [ ] **Step 2: Rodar e confirmar a falha**
- [ ] **Step 3: Implementar** seguindo o padrão de `CustomersEndpoints.cs` (filtro de arquivados, `Invalid(...)`, `db.Audit(http.User, ...)`).
- [ ] **Step 4: Rodar e confirmar que passam** (`dotnet test`).
- [ ] **Step 5: Commit** (somente com autorização)

```bash
git add apps/api/Endpoints/BillingEndpoints.cs tests/integration/ProductsApiTests.cs
git commit -m "feat(billing): cadastro de produtos"
```

---

### Task 6: API de assinaturas

**Files:**
- Modify: `apps/api/Endpoints/BillingEndpoints.cs`
- Test: `tests/integration/SubscriptionsApiTests.cs`

**Interfaces:**
- Consumes: `SubscriptionCycle` (Task 1), `Product` (Task 5).
- Produces rotas:
  - `GET /subscriptions?customerId&status&page` (todos); 50 por página.
  - `GET /subscriptions/{id:guid}` (todos): 404 para outro tenant.
  - `POST /subscriptions` (Owner, Admin, Finance): body `SubscriptionRequest(Guid CustomerId, Guid ProductId, decimal? Amount, int DayOfMonth, DateOnly StartDate, DateOnly? EndDate)`; 201. `Amount` nulo copia `UnitPrice`. Regras: cliente e produto ativos no tenant (erro em `customerId`/`productId`); `DayOfMonth` 1 a 31; `StartDate >= hoje` (data civil do tenant); `EndDate >= StartDate`. `NextDueDate = StartDate` e `Description = produto.Name`.
  - `PUT /subscriptions/{id:guid}` (Owner, Admin, Finance): altera `Amount` e `DayOfMonth`, só para ciclos futuros; 204. Não permitido em assinatura `Cancelled` ou `Finished`.
  - `POST /subscriptions/{id:guid}/pause` (Owner, Admin, Finance): `Active → Paused`; 204; 409 em outro status.
  - `POST /subscriptions/{id:guid}/resume` (Owner, Admin, Finance): `Paused → Active`; `NextDueDate` vai para o primeiro ciclo com vencimento `>= hoje` (data civil do tenant), usando `SubscriptionCycle.Next` a partir do `NextDueDate` atual até cumprir a condição; 204.
  - `POST /subscriptions/{id:guid}/cancel` (Owner, Admin, Finance): `Active|Paused → Cancelled`, `CancelledAt = agora`; 204; 409 se já estiver `Cancelled` ou `Finished`.
- Auditoria: `subscription.created`, `subscription.updated`, `subscription.paused`, `subscription.resumed`, `subscription.cancelled`.

- [ ] **Step 1: Escrever testes que falham**

```csharp
[Fact] public async Task CreateSubscription_NoAmount_UsesProductPrice()
[Fact] public async Task CreateSubscription_CustomerFromOtherTenant_ReturnsValidationProblemOnCustomerId()
[Fact] public async Task CreateSubscription_DayOutOfRange_ReturnsValidationProblemOnDayOfMonth()
[Fact] public async Task Resume_AfterLongPause_SetsNextDueDateToFirstCycleFromToday()
[Fact] public async Task Cancel_AlreadyCancelled_ReturnsConflict()
[Fact] public async Task UpdateAmount_DoesNotChangeExistingCharges()
```

- [ ] **Step 2: Rodar e confirmar a falha**
- [ ] **Step 3: Implementar.** Atualizar `Status` e campos na mesma requisição, sempre com auditoria.
- [ ] **Step 4: Rodar e confirmar que passam** (`dotnet test`).
- [ ] **Step 5: Commit** (somente com autorização)

```bash
git add apps/api/Endpoints/BillingEndpoints.cs tests/integration/SubscriptionsApiTests.cs
git commit -m "feat(billing): assinaturas com pausa, retomada e cancelamento"
```

---

### Task 7: Documentação e ADR

**Files:**
- Modify: `docs/specs/README.md` (incluir PRD-001 e SUB-001 a SUB-010 do design; no §6 da lista de requisitos ou em seção nova "Produtos e assinaturas")
- Modify: `docs/specs/README.md` (WEB-003: acrescenta "Produtos" e "Assinaturas")
- Create: `docs/adr/0006-emissao-assinaturas-worker.md` (decisão: job no worker, não agendador externo; motivo: PLANEJAMENTO §9)
- Modify: `PLANEJAMENTO.md` (acompanhamento: entrega e pendências reais)

**Interfaces:** nenhuma.

- [ ] **Step 1: Atualizar os textos** com os IDs e as decisões do design. Os IDs da spec seguem o design, sem renumerar os existentes.
- [ ] **Step 2: Conferir** que cada requisito novo tem teste apontado, ou pendência declarada.
- [ ] **Step 3: Commit** (somente com autorização)

```bash
git add docs PLANEJAMENTO.md
git commit -m "docs(billing): requisitos e ADR da emissão de assinaturas"
```

---

### Task 8: Telas web

**Files:**
- Create: `apps/web/src/app/(dashboard)/products/page.tsx`, `products-form.tsx`, `product-actions.ts`
- Create: `apps/web/src/app/(dashboard)/subscriptions/page.tsx`, `subscription-actions.ts`, `subscription-form.tsx`
- Modify: `apps/web/src/app/(dashboard)/customers/page.tsx` (seção "Assinaturas" com "Nova assinatura")
- Modify: `apps/web/src/app/(dashboard)/nav-links.tsx` (links "Produtos" e "Assinaturas")

**Interfaces:**
- Consumes: rotas da Task 5 e Task 6 via `api()` de `@/lib/api`.
- Padrões a seguir: `customers/contact-actions.ts` (server action com `revalidatePath`, mensagens de erro por status HTTP), `lib/roles.ts` para ocultar ações sem permissão (papéis escritos como texto).

**Antes de escrever código:** ler `apps/web/node_modules/next/dist/docs/` para os padrões de App Router do Next 16 (AGENTS.md do web).

- [ ] **Step 1: Ler a documentação do Next** nas páginas de server actions e formulários.
- [ ] **Step 2: Implementar** as telas com rótulos explícitos, foco visível, erros anunciados e modo cartão em telas estreitas (WEB-008, WEB-009). Valor pré-preenchido com o preço do produto.
- [ ] **Step 3: Rodar** `npm --prefix apps/web run lint` e `npm --prefix apps/web run typecheck`. Expected: sem erros.
- [ ] **Step 4: Commit** (somente com autorização)

```bash
git add apps/web/src
git commit -m "feat(web): telas de produtos e assinaturas"
```

Pendência declarada: o web não tem executor de testes. Verificação manual em 320 px e por teclado fica pendente.

---

### Task 9: Verificação final

**Files:** nenhum.

- [ ] **Step 1:** `dotnet build` — expected: sem warnings.
- [ ] **Step 2:** `dotnet test` — expected: todos passam; anotar o total.
- [ ] **Step 3:** `dotnet format --verify-no-changes --no-restore` — expected: sem saída de erro.
- [ ] **Step 4:** `npm --prefix apps/web run lint` e `npm --prefix apps/web run typecheck` — expected: sem erros.
- [ ] **Step 5:** Reportar o que foi validado e as pendências reais: PostgreSQL com índice único e concorrência, verificação manual no navegador, implantação na VPS (ordem: migration, worker, API).

---

## Self-review

- **Cobertura da spec:** PRD-001 (Task 5); SUB-001 (Task 6); SUB-002 (Task 6, `Description`/`Amount` copiados); SUB-003 e SUB-004 (Tasks 2 e 4); SUB-005 (Tasks 4 e 6); SUB-006 (Task 4 e Review Focus 2); SUB-007 (Tasks 1, 4 e 6); SUB-008 (Task 6); SUB-009 (Tasks 4, 5, 6); SUB-010 (Task 3). Cobertas.
- **Consistência de tipos:** `SubscriptionCycle.Next`, `IsIssuable`, `ChargeDraft`, `ChargeIssuer.StageAsync` e `SubscriptionBiller.RunAsync` aparecem com a mesma assinatura nas tasks que os usam.
- **Proporção:** o plano descreve decisões; os corpos de código ficaram para o implementador, exceto os nomes de teste e as assinaturas.
- **Lacunas registradas:** índice único e concorrência só em PostgreSQL real; verificação manual do web. Ambas aparecem como pendências, não como concluídas.
