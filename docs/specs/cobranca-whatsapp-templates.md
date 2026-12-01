# Cobrança personalizada por WhatsApp com templates

Status: implementada (validação ponta a ponta pendente) · Data: 2026-11-30 · Módulos: Messaging (principal), Billing, Customers, Tenancy

Complementa a seção 5 (Mensageria e WhatsApp) de `README.md`. Os requisitos novos continuam a numeração `MSG-012` em diante.

## 1. Objetivo

Permitir que a empresa envie, pelo WhatsApp, mensagens de cobrança com os dados de cada cliente (nome, valor, vencimento, parcela), tanto automaticamente pela régua quanto manualmente a partir de uma cobrança, sem enviar para quem não consentiu, sem duplicar e sem cobrar o que já foi pago.

### Situação atual

- Templates são cadastrados com nome da Meta, idioma e versão (`MessageTemplate`), e regras da régua com deslocamento em dias (`CollectionRule`).
- Ao criar uma cobrança para um contato com opt-in, a API agenda uma `Message` por regra ativa, calculada sobre o **primeiro** vencimento, às 12:00 UTC.
- O `WhatsAppDispatcher` envia o template **sem parâmetros**: todos os clientes recebem o mesmo texto.
- Não há envio manual nem verificação, no momento do envio, se a cobrança foi paga/cancelada ou se o contato fez opt-out.
- Na VPS de homologação o WhatsApp está desligado (`WhatsApp__Enabled: "false"`).

## 2. Escopo

### Objetivos

1. Templates com variáveis mapeadas para dados da cobrança.
2. Régua aplicada a **cada parcela**, no horário local do tenant.
3. Verificação de elegibilidade no momento do envio (pago, cancelado, opt-out).
4. Envio manual de uma cobrança, com pré-visualização.
5. Envio em lote para cobranças em atraso selecionadas.

### Fora do escopo

- Criar ou submeter templates para aprovação na Meta pelo EasyCob (continua sendo feito no Gerenciador do WhatsApp).
- Mensagens de texto livre e janela de 24 h de atendimento; caixa de entrada de respostas.
- Cabeçalho com mídia, botões, link de pagamento/PIX (não existe link de pagamento no produto).
- Campanhas que não sejam cobrança.

### Anti-objetivos (falha mesmo que "funcione")

- Enviar para contato sem opt-in ou após opt-out.
- Cobrar parcela já paga ou cobrança cancelada.
- O mesmo cliente receber a mesma cobrança duas vezes por clique repetido, reprocessamento ou retry.
- Dados de um tenant aparecerem na mensagem de outro.

## 3. Conceitos

- **Variável de template**: posição `{{n}}` do corpo do template aprovado na Meta. O EasyCob não conhece o texto; conhece apenas quantas variáveis existem e qual campo preenche cada uma.
- **Campo**: dado do catálogo fixo abaixo. Não há texto livre por variável, para evitar erro de digitação e vazamento de dados.

| Campo | Exemplo renderizado | Origem |
|-------|---------------------|--------|
| `cliente.nome` | Maria Souza | `Customer.Name` |
| `empresa.nome` | Padaria Central | `Tenant.Name` |
| `cobranca.descricao` | Mensalidade novembro | `Charge.Description` |
| `cobranca.saldo` | R$ 1.250,00 | `Charge.Amount` − pagamentos |
| `parcela.numero` | 2/6 | `Installment.Number` / total |
| `parcela.valor` | R$ 208,33 | `Installment.Amount` |
| `parcela.vencimento` | 15/12/2026 | `Installment.DueDate` |
| `parcela.dias_atraso` | 3 | data civil do tenant − vencimento (mínimo 0) |

Valores monetários usam a moeda do tenant (`Tenant.Currency`) e cultura `pt-BR`; datas `dd/MM/yyyy`.

## 4. Requisitos

### Templates com variáveis

- **MSG-012** Ao cadastrar um template, Owner/Admin informa a lista ordenada de campos do corpo (0 a 10), cada um do catálogo da seção 3. Campo desconhecido é rejeitado com 400.
- **MSG-013** O mapeamento faz parte da versão: alterar campos cria nova versão; versões anteriores continuam válidas para mensagens já agendadas.
- **MSG-014** O template pode guardar um texto de referência opcional (cópia do corpo aprovado, com `{{1}}`…) usado só para pré-visualização. O número de `{{n}}` no texto deve coincidir com a quantidade de campos.
- **MSG-015** O dispatcher envia `components: [{ type: "body", parameters: [{ type: "text", text }] }]` na ordem do mapeamento. Template sem campos é enviado sem `components` (comportamento atual).

### Régua por parcela

- **MSG-016** Criar cobrança agenda uma mensagem por **parcela** × regra ativa, com `ScheduledAt` = vencimento da parcela + `DaysOffset`, às 09:00 no `Tenant.TimeZone`, convertido para UTC.
- **MSG-017** Agendamentos cujo horário já passou no momento da criação não são criados (não se envia lembrete atrasado em lote ao cadastrar cobranças antigas).
- **MSG-018** Existe no máximo uma mensagem automática por (parcela, regra): chave única no banco.

### Elegibilidade no envio

- **MSG-019** Imediatamente antes de chamar a Meta, o dispatcher reavalia: cobrança Paga ou Cancelada, parcela quitada, cliente arquivado, contato sem opt-in ou com opt-out. Qualquer um encerra a mensagem no novo estado **Cancelada** com motivo (`charge-paid`, `charge-cancelled`, `installment-paid`, `customer-archived`, `no-opt-in`, `opt-out`, `duplicate`), sem chamar a Meta. O dispatcher também descarta, com motivo `duplicate`, a mensagem cuja mesma parcela e template já foi enviada (Enviada/Entregue/Lida) nas últimas 24 h — por exemplo, um envio manual feito antes do lembrete da régua. Como pagamentos são registrados por cobrança, a parcela *n* é considerada quitada quando o total pago cobre a soma das parcelas 1..*n* (pagamentos abatem as parcelas mais antigas primeiro).
- **MSG-020** Os valores renderizados são calculados no envio (refletem o saldo atual) e gravados na mensagem para rastreabilidade. Não entram em logs (MSG-011).

### Envio manual

- **MSG-021** Owner, Admin, Finance e Collector podem enviar uma cobrança agora, escolhendo template e parcela (padrão: a parcela em aberto de vencimento mais antigo).
- **MSG-022** Antes de confirmar, a interface mostra a pré-visualização: o texto de referência preenchido ou, sem ele, a lista "variável → valor".
- **MSG-023** Envio manual é rejeitado com 409 se já existir mensagem Pendente/Enviando agendada para as próximas 24 h, ou Enviada/Entregue/Lida nas últimas 24 h, para a mesma parcela e template. Lembretes da régua agendados para depois disso não bloqueiam o envio.
- **MSG-024** O envio manual aceita `Idempotency-Key`; repetir a chave devolve a mesma mensagem sem criar outra.
- **MSG-025** Envio manual gera auditoria `message.manual-sent` com usuário, cobrança, parcela e template.

### Envio em lote

- **MSG-026** Owner, Admin e Finance podem enviar um template para até 200 cobranças Em atraso selecionadas. Cada item segue MSG-019/MSG-023; o retorno informa por cobrança: agendada, ignorada (motivo) ou inválida.
- **MSG-027** O lote é escalonado (`ScheduledAt` espaçado) para respeitar o limite de vazão do número na Meta; o espaçamento é configurável por ambiente.

### Interface

- **WEB-011** Cadastro de template com seleção ordenada de campos e texto de referência opcional.
- **WEB-012** Na cobrança: ação "Enviar por WhatsApp" com escolha de template/parcela, pré-visualização e confirmação; botão desabilitado com explicação quando o contato não tem opt-in.
- **WEB-013** Lista de cobranças em atraso com seleção múltipla e "Enviar cobrança em lote", mostrando o resultado por item.
- **WEB-014** Mensagens mostram cobrança, parcela, template/versão, origem (régua/manual/lote) e motivo de cancelamento.

## 5. Modelo de dados (proposta)

- `MessageTemplate`: `+ Parameters` (`text[]`, coleção primitiva do Npgsql, lista ordenada de campos), `+ BodyPreview` (texto, opcional).
- `Message`: `+ InstallmentId` (nullable, FK composta com tenant), `+ CollectionRuleId` (nullable), `+ Origin` (`Rule`/`Manual`/`Bulk`), `+ RenderedParameters` (`text[]`, coleção primitiva do Npgsql), `+ CancelReason`; `+ IdempotencyKey` com índice único por tenant.
- `MessageStatus`: `+ Cancelled` (acrescentado ao final para preservar os valores inteiros existentes).
- Índice único parcial `(tenant_id, installment_id, collection_rule_id)` para mensagens de régua.
- Migração compatível com rolling deploy (DAT-001): colunas novas anuláveis; mensagens antigas sem parcela continuam enviáveis sem parâmetros.
- **Implantação**: aplicar a migração → implantar o worker → implantar a API (o worker junto com a API ou antes dela, nunca depois). Com API nova e worker antigo, templates com variáveis seriam enviados sem `components`, a Meta responderia 400 e a mensagem falharia após 5 tentativas, sem a reavaliação de elegibilidade (MSG-019). Rollback: o `Down` da migração não altera mensagens já em `status = 6` (Cancelada), que versões anteriores da interface exibem como estado desconhecido.

## 6. Decisões de projeto

- **Renderização em Core, sem dependência entre módulos**: um helper estático `TemplateRenderer` em `Modules/Messaging` recebe o mapeamento e um dicionário campo → valor já formatado; quem monta o dicionário é a API/worker (que podem ler todos os módulos). Mantém o teste de arquitetura e permite teste unitário puro, como `InstallmentSchedule`.
- **Renderizar no envio, não no agendamento**: o saldo e os dias de atraso mudam até a data do envio.
- **Catálogo fixo de campos em vez de expressões**: menos flexível, mas impede erro de configuração e PII inesperada; novos campos entram por código.
- **Horário fixo 09:00 local**: suficiente para o MVP; horário configurável por tenant fica para evolução.

### Alternativas consideradas

| Alternativa | Por que não |
|-------------|-------------|
| Guardar o texto completo e enviar mensagem livre | A Meta só permite mensagem iniciada pela empresa via template aprovado. |
| Renderizar ao agendar | Mensagem sairia com saldo desatualizado após pagamento parcial. |
| Mapeamento por expressão livre (`{{customer.Name}}`) | Erros só aparecem no envio; risco de expor campos sensíveis. |
| Sincronizar templates da Meta pela Graph API | Exige permissões extras do WABA; fica para Fase 4. |

## 7. Critérios de aceite

```gherkin
Cenário: lembrete personalizado pela régua
  Dado um template "cobranca_vencendo" com campos [cliente.nome, parcela.valor, parcela.vencimento]
  E uma regra ativa de -3 dias
  E um cliente "Maria" com opt-in e tenant em America/Sao_Paulo
  Quando crio uma cobrança de R$ 600,00 em 3 parcelas com primeiro vencimento em 10/01/2027
  Então são agendadas 3 mensagens, a primeira para 07/01/2027 09:00 em São Paulo
  E a primeira é enviada com os parâmetros ["Maria", "R$ 200,00", "10/01/2027"]

Cenário: parcela paga antes do lembrete
  Dado uma mensagem agendada para a parcela 2
  Quando a parcela 2 é quitada antes do horário
  Então a mensagem termina Cancelada com motivo "installment-paid" e a Meta não é chamada

Cenário: envio manual repetido
  Dado uma cobrança em atraso com contato com opt-in
  Quando o Collector envia o template "cobranca_atraso" duas vezes seguidas
  Então a primeira é agendada e a segunda recebe 409

Cenário: lote com contato sem consentimento
  Dado 3 cobranças em atraso, uma delas de cliente sem opt-in
  Quando o Finance envia em lote
  Então 2 são agendadas e 1 é ignorada com motivo "no-opt-in"
```

## 8. Dependências e riscos

- Templates precisam estar aprovados na Meta com o mesmo número de variáveis; divergência gera erro `meta-400` no envio (código da Meta gravado em `FailureCode`).
- Validação ponta a ponta exige número de teste da Meta e `WhatsApp__Enabled=true` em um ambiente; a homologação atual está com WhatsApp desligado.
- Vazão e qualidade do número na Meta limitam o lote (MSG-027).
- Pré-requisito técnico: cobertura de teste do dispatcher (pendência registrada em `PLANEJAMENTO.md`).
