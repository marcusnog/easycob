# Produtos e assinaturas recorrentes — design

Data: 2026-12-01
Status: **aprovado em 01/12/2026**, com emissão 5 dias antes do vencimento (`LeadDays = 5`). Plano: [../plans/2026-12-01-produtos-assinaturas.md](../plans/2026-12-01-produtos-assinaturas.md)
Tamanho: projeto (documento completo)

## Intenção

Empresas vendem sistemas e serviços cobrados por mensalidade. Hoje o EasyCob só cria cobranças avulsas: o operador digita descrição, valor e parcelas a cada vez, e nada se repete sozinho. O objetivo é cadastrar **produtos**, vincular um produto a um **cliente** com valor e recorrência mensal, e fazer o sistema **gerar a cobrança de cada ciclo automaticamente**. Cada cobrança gerada entra na régua de WhatsApp já existente.

Exemplo: "Sistema X", R$ 150,00, todo dia 10, para o cliente Y, começando em janeiro.

## Metas

- Cadastrar, listar, editar e arquivar produtos (nome, descrição, preço de referência).
- Vincular cliente e produto como **assinatura**: valor, dia de vencimento, início e fim opcional.
- Gerar automaticamente, uma vez por ciclo, a cobrança com vencimento no dia do ciclo.
- Pausar, retomar e cancelar assinaturas.
- Garantir que nenhum ciclo gere cobrança duplicada, mesmo com reexecução do job.

O cadastro de cliente já existe (nome, documento, contatos, consentimento). Não há mudança no cliente além de exibir as assinaturas dele.

## Não-metas (MVP)

- Periodicidades diferentes de mensal (trimestral, anual, semanal).
- Cobrança proporcional no primeiro ou no último mês.
- Histórico de preços e reajuste automático por índice.
- Descontos, cupons, impostos, nota fiscal, cobrança por uso.
- Pagamento automático (Pix, boleto, cartão): continuam fora do MVP pela spec.
- Alterar cobranças já emitidas quando a assinatura muda.

## Anti-metas

- Emitir duas cobranças para o mesmo ciclo.
- Emitir cobrança de assinatura pausada ou encerrada.
- Cobrar retroativamente os ciclos do período em que a assinatura ficou pausada.
- Uma assinatura de um tenant referenciar cliente ou produto de outro.

## Restrições

- Monólito modular: o código de `Billing` e `Customers` não se referencia diretamente (testes de arquitetura). O vínculo é por identificador, como `Charge.CustomerId` já faz.
- Datas civis de negócio usam `Tenant.TimeZone`. O job processa cada tenant em escopo próprio, como `OverdueUpdater`.
- Sem infraestrutura nova (sem EventBridge ou agendador externo), conforme `PLANEJAMENTO.md` §9.
- Dinheiro em `decimal(18,2)`, arredondamento `AwayFromZero` (BIL-002).
- Régua de WhatsApp: mensagens com horário já passado são descartadas (MSG-018). Isso fixa quando a cobrança precisa existir (ver "Emissão antecipada").

## Abordagens

1. **Job periódico no worker, por tenant (recomendada).** Segue o padrão de `OverdueUpdater`, roda de hora em hora e não exige infraestrutura nova. A reexecução é segura porque o índice único de ciclo impede duplicidade. Trade-off: a cobrança pode surgir até uma hora depois do horário previsto.
2. **Agendador externo (cron ou EventBridge Scheduler) chamando um endpoint interno.** Precisa de credencial própria e de um serviço a mais para operar. Rejeitada pelo custo e pela complexidade que `PLANEJAMENTO.md` §9 pede evitar no MVP.
3. **Uma mensagem SQS por ciclo com atraso.** Rejeitada: o atraso máximo do SQS é de 15 minutos, então seria preciso reagendar continuamente, e o estado ficaria espalhado pela fila.

**Escolhida: 1.**

## Modelo de dados

Em `apps/api/EasyCob.Core/Modules/Billing/Entities.cs`, junto de `Charge`:

- **`Product`** (`ITenantEntity`): `Id`, `TenantId`, `Name` (obrigatório, até 120), `Description` (opcional, até 500), `UnitPrice` (decimal > 0), `CreatedAt`, `ArchivedAt`.
- **`Subscription`** (`ITenantEntity`): `Id`, `TenantId`, `CustomerId`, `ProductId`, `Description` (cópia do nome do produto), `Amount` (decimal > 0), `DayOfMonth` (1 a 31), `NextDueDate` (`DateOnly`, vencimento do próximo ciclo), `EndDate` (`DateOnly?`), `Status` (`Active`, `Paused`, `Cancelled`, `Finished`), `CreatedAt`, `CancelledAt`.
- **`Charge`** ganha `SubscriptionId` (`Guid?`) e `PeriodDate` (`DateOnly?`, vencimento do ciclo que originou a cobrança).

Restrições:

- Chaves alternativas `(TenantId, Id)` em `Product` e `Subscription`; chaves estrangeiras compostas com `Restrict`, como nas demais entidades.
- Índice único `(TenantId, SubscriptionId, PeriodDate)` com filtro `subscription_id IS NOT NULL`. É a garantia de um ciclo, uma cobrança (SUB-004).
- Migration nova, somente aditiva: tabelas novas e colunas nulas em `charges`. Compatível com rolling deploy (DAT-001). Ordem de implantação: migration, worker, API, igual à entrega de templates.

## Emissão antecipada

Uma cobrança só nasce quando `hoje >= NextDueDate - LeadDays`. Com isso a régua com lembretes antes do vencimento (offsets negativos) continua funcionando, porque a cobrança já existe quando o lembrete deveria sair. Lembretes mais antecipados que `LeadDays` são descartados pelo mesmo mecanismo de MSG-018, como já acontece hoje.

`LeadDays` é constante no código nesta entrega (proposta: 5). Ver pergunta final.

## Ciclo do worker

`SubscriptionBiller` (hosted service, de hora em hora, igual a `OverdueUpdater`). Para cada tenant, com `today` pela data civil do tenant:

1. Seleciona assinaturas `Active` com `NextDueDate - LeadDays <= today`.
2. Para cada uma, em uma transação:
   - enquanto `Active` e `today >= NextDueDate - LeadDays`:
     - cria a `Charge` (`SubscriptionId`, `PeriodDate = NextDueDate`, `DueDate = NextDueDate`, `Amount`, `Description`), com uma parcela (`InstallmentSchedule.Create(..., 1, ...)`);
     - agenda as mensagens da régua com a mesma lógica de `POST /charges`;
     - grava `billing.charge-created.v1` na outbox, com `SubscriptionId`;
     - avança `NextDueDate` para o mesmo dia do mês seguinte (ajustado ao último dia do mês, BIL-004);
     - se `EndDate` existir e `NextDueDate > EndDate`, muda para `Finished` e não gera mais ciclos.
   - grava a transação.
3. Se a inserção bater no índice único (outro processo gerou o ciclo), reverte a transação da assinatura e segue. Isso não é erro.

**Atualização do ciclo e da cobrança na mesma transação:** se a cobrança não for salva, `NextDueDate` também não avança, e o próximo ciclo da hora seguinte tenta de novo.

Para reaproveitar a lógica de emissão e agendamento, ela sai do endpoint `POST /charges` e vai para um serviço em `apps/api/EasyCob.Core/Composition/` (`ChargeIssuer`), usado pelo endpoint e pelo worker. O comportamento do endpoint não muda, e os testes de cobrança existentes precisam continuar passando.

## Regras de negócio

- **Pausar:** não gera ciclos enquanto pausada. Não avança `NextDueDate`.
- **Retomar:** `NextDueDate` vai para o primeiro ciclo cujo vencimento seja hoje ou depois (pela data civil do tenant), sem cobrar os ciclos do período pausado.
- **Cancelar:** interrompe os ciclos futuros. Cobranças já emitidas seguem as regras normais de cobrança, inclusive BIL-009 (não cancelam se houver pagamento).
- **Alterar valor ou dia:** vale apenas para os ciclos futuros. Cobranças já emitidas não mudam.
- **Alterar produto:** o vínculo guarda cópia do nome e do valor. Mudar o preço do produto não altera assinaturas existentes.
- **Início:** a data de início é o primeiro vencimento. Precisa ser hoje ou depois, pela data civil do tenant.
- **Ciclos perdidos:** se o worker ficar parado, os ciclos perdidos são emitidos um a um, com o vencimento original. Nenhum ciclo é descartado. Ver pergunta de decisão.
- **Fim:** a data de fim é inclusiva. Ciclo com vencimento depois do fim não é emitido.

## Endpoints

Ficam em `apps/api/Endpoints/BillingEndpoints.cs`, que é o arquivo do módulo (regra de AGENTS.md).

| Método | Rota | Papéis | Observação |
|---|---|---|---|
| GET | `/products?search&page` | todos | omite arquivados; 50 por página (API-005) |
| POST | `/products` | Owner, Admin, Finance | 201 com localização |
| PUT | `/products/{id}` | Owner, Admin, Finance | 204 |
| DELETE | `/products/{id}` | Owner, Admin | arquiva; 204 |
| GET | `/subscriptions?customerId&status&page` | todos | 50 por página |
| GET | `/subscriptions/{id}` | todos | |
| POST | `/subscriptions` | Owner, Admin, Finance | 201; valor padrão = preço do produto |
| PUT | `/subscriptions/{id}` | Owner, Admin, Finance | altera valor e dia; 204 |
| POST | `/subscriptions/{id}/pause` | Owner, Admin, Finance | 204 |
| POST | `/subscriptions/{id}/resume` | Owner, Admin, Finance | 204 |
| POST | `/subscriptions/{id}/cancel` | Owner, Admin, Finance | 204 |

Validação em Problem Details com erros por campo (API-002). Cliente e produto precisam estar ativos no tenant. Todas as rotas filtram pelo tenant atual (TEN-003).

Auditoria (AUD-001): `product.created`, `product.updated`, `product.archived`, `subscription.created`, `subscription.updated`, `subscription.paused`, `subscription.resumed`, `subscription.cancelled`. A emissão feita pelo worker não tem usuário; registra ator `sistema`.

## Web

- Nova tela `/products`: lista (nome, preço, situação), criar, editar, arquivar. Em telas estreitas, modo cartão (WEB-009). Foco visível e rótulos (WEB-008).
- Nova tela `/subscriptions`: lista com filtro por situação, pausar, retomar e cancelar.
- Tela de cliente: seção "Assinaturas" com o botão "Nova assinatura" (produto, valor pré-preenchido, dia, início, fim opcional).
- Navegação (WEB-003): acrescenta "Produtos" e "Assinaturas".

## Requisitos novos (serão incluídos em `docs/specs/README.md`)

- **PRD-001** Produto exige nome e preço positivo. Arquivar não apaga fisicamente.
- **SUB-001** Assinatura exige cliente e produto ativos do tenant, valor positivo, dia de 1 a 31 e início hoje ou depois (data civil do tenant).
- **SUB-002** No vínculo, valor e descrição são copiados do produto. Mudança posterior no preço do produto não altera assinaturas existentes.
- **SUB-003** Para cada ciclo, o worker emite uma cobrança com uma parcela, vencimento no ciclo e régua aplicada.
- **SUB-004** Cada ciclo gera no máximo uma cobrança, mesmo com reexecução ou concorrência (índice único).
- **SUB-005** Assinatura pausada ou encerrada não gera cobrança. Retomar não cobra os ciclos do período pausado.
- **SUB-006** Ciclos perdidos por indisponibilidade do worker são emitidos, um por ciclo, com o vencimento original.
- **SUB-007** A cobrança é emitida `LeadDays` dias antes do vencimento. Assinatura com fim não gera ciclo com vencimento depois do fim.
- **SUB-008** Cancelamento interrompe ciclos futuros e não altera cobranças já emitidas.
- **SUB-009** Ações de produto e assinatura geram auditoria. Emissão pelo worker registra ator `sistema`.
- **SUB-010** Cobrança de assinatura gera o mesmo evento `billing.charge-created.v1` da cobrança manual, com `SubscriptionId`.

## Testes previstos

- Unitários: cálculo do próximo ciclo (dia 31 em fevereiro, ano bissexto, fim de mês), data civil por fuso (São Paulo versus UTC), fim de assinatura e retomada após pausa.
- Integração (EF InMemory, como o restante): validação e autorização; isolamento entre tenants (produto ou cliente de outro tenant não vincula); reexecução do job não duplica cobrança; cobrança cancelada ou pausada não é emitida; ciclos perdidos são emitidos com a data original; a régua é agendada para a cobrança emitida.
- Regressão: testes de `POST /charges` continuam passando após a extração de `ChargeIssuer`.
- Web: lint e typecheck. O web não tem executor de testes; a verificação manual de 320 px e teclado fica pendente, como nas entregas anteriores.

Ponto não coberto pelos testes InMemory: a concorrência real do índice único e o comportamento de `ON CONFLICT`/`DbUpdateException` no PostgreSQL. Fica como pendência de integração real.

## Abordagens e decisões

Decisões tomadas por mim (podem ser alteradas na aprovação):

1. Abordagem 1 (job no worker, de hora em hora).
2. Dia de vencimento de 1 a 31, com ajuste ao último dia do mês (BIL-004).
3. Pausar não gera ciclos. Retomar começa no próximo ciclo a partir de hoje.
4. Escrita de produto e assinatura: Owner, Admin e Finance. Leitura: todos os papéis.
5. Alteração de valor ou dia vale apenas para ciclos futuros.
6. Produto sem histórico de preços e sem unicidade de nome.
7. Ciclos perdidos são todos emitidos (SUB-006).
8. Navegação ganha "Produtos" e "Assinaturas".

Decisão de negócio pendente: `LeadDays` (proposta 5 dias). Muda quando a cobrança aparece para o cliente e quais lembretes da régua valem para assinaturas.

## O que fica para o construtor

- Forma exata da migration e da chave composta de `Subscription` e `Product`.
- Nomes de classes e arquivos dentro de `Billing` e `Composition`, desde que respeitem os testes de arquitetura.
- Ordem das tarefas (será definida no plano de implementação).
- Se um ADR é necessário para o job de emissão (AGENTS.md pede ADR para mudança arquitetural consequente). Proposta: sim, ADR 0006 "Emissão de assinaturas pelo worker".
