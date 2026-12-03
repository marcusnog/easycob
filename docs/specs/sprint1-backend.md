# Sprint 1 — regras de backend

Critérios: cards 1 a 8 do quadro EasyCob. O contrato de clientes, produtos e mensalidades do PR 6 é a base definitiva desta evolução; as regras abaixo foram confirmadas pelo PO em 02/12/2026. O PR 4 permanece independente e suas funções necessárias serão adaptadas ao modelo do PR 6.

- A geração recorrente ocorre por padrão 5 dias antes do vencimento, configurável por empresa. Dias de referência 29 a 31 permanecem válidos, ajustados ao último dia do mês.
- A régua usa o fuso da empresa: segunda a sexta, 08h–20h, e sábado, 08h–14h; não envia em domingos ou feriados nacionais. Janelas e dias são configuráveis por empresa; fora da janela, reagendar para a próxima.
- Após o vencimento, multa única padrão de 2% sobre o original e juros simples padrão de 1% ao mês, proporcionais aos dias corridos na base de 30 dias. Arredondar somente o total final para dois decimais, meio para cima. Parcelas iguais truncadas em centavos, com a diferença na última.
- Finance consulta todas as carteiras e pode dar baixa e cancelar qualquer dívida. Apenas Owner e Admin criam ou alteram carteiras. Finance responsável por carteira tem nela o mesmo acesso de Collector; Collector acessa somente as próprias.
- OTP de seis dígitos, uso único, validade de dez minutos: template de autenticação WhatsApp ou, sem WhatsApp válido, e-mail. Cinco erros bloqueiam por quinze minutos.
- O envio de e-mail usa adaptador SMTP configurável por host, porta, usuário, senha e remetente; desenvolvimento e homologação usam capturador local. O template de autenticação WhatsApp ainda depende de aprovação da Meta; nome e idioma são configuráveis por empresa, idioma padrão `pt_BR`.
- Cliente novo exige carteira; ao editar cliente legado sem carteira é necessário atribuir uma. Finance, Admin e Owner ainda podem consultar, atribuir carteira, baixar e cancelar dívidas desses clientes. Sem carteira, não participa da régua, envio manual ou chatbot; a lista deve permitir o filtro e apresentar o motivo `sem carteira`. Não criar carteira padrão automaticamente.
- Negociação padrão: desconto à vista de até 100% da multa e juros, sem desconto no principal; até seis parcelas sem juros adicionais e mínimo de R$ 50 por parcela. A carteira pode sobrescrever cada limite de negociação e os dias da régua; campos omitidos herdam individualmente o valor da empresa. Antecedência de geração, horário comercial, fuso, multa e juros são exclusivos da empresa.

Estas regras são requisitos; a presença deste documento não comprova implementação nem aceite.

## Carteiras — contrato proposto

`GET /portfolios?active=true&page=1` retorna até 50 carteiras em um array. `GET /portfolios/{id}` retorna uma carteira. Os dois incluem `id`, `name`, `description`, `responsibleUserId`, `active`, `customerCount` e `openAmount`: este último é um número decimal em reais, somando os saldos das cobranças abertas dos clientes ativos da carteira.

`POST /portfolios` e `PUT /portfolios/{id}` aceitam `{"name":"Carteira A","description":"...","responsibleUserId":"...","active":true}`. Somente Owner e Admin escrevem; Finance consulta todas, Collector somente as próprias. Clientes recebem `portfolioId`; carteira inativa não aceita nova atribuição e impede disparos de cobrança. Este contrato está em desenvolvimento e sujeito à validação.

## Clientes — contrato em desenvolvimento

`POST /customers` recebe `name`, CPF/CNPJ em `document` e `portfolioId` obrigatório. `PUT /customers/{id}` exige `portfolioId` quando o cliente ainda não tem carteira; para clientes já atribuídos, a omissão preserva a carteira. `GET /customers?withoutPortfolio=true` filtra clientes sem carteira; lista e detalhe retornam `portfolioId` e `collectionIneligibleReason`, com valor `sem carteira` para legados sem atribuição. Documento inválido retorna `400`; duplicado retorna `409` com `customerId` quando o registro é visível ao usuário. A importação exige `portfolioId` na query e CPF/CNPJ válido por linha. O motivo interno de bloqueio para mensagens é `no-portfolio`.

Em `POST /customers/{id}/contacts`, o telefone é normalizado em E.164 com `+`; números nacionais de 10 ou 11 dígitos recebem o prefixo brasileiro `55`. `consentSource` registra a origem do opt-in; o endpoint de consentimento aceita `source` e `reason`. Listagem e detalhe indicam `sem WhatsApp válido`, `sem consentimento ou opt-out` ou `carteira inativa` quando cabível.

O detalhe pode consultar vínculos em `GET /customers/{id}/subscriptions`, dívidas em `GET /charges?customerId={id}` e histórico em `GET /messages?customerId={id}`; os filtros são aplicados antes da paginação e respeitam o escopo de carteira.
