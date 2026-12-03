# Clientes, produtos e mensalidades — contrato da API

A API usa as rotas abaixo sem prefixo de versão. A empresa é obtida exclusivamente do token. Listagens retornam arrays, com `page` iniciando em 1 e até 50 itens; filtros são aplicados antes da paginação. Datas usam `AAAA-MM-DD` e competência usa `AAAA-MM`.

- `GET /customers?search=...&page=1` busca nome ou documento normalizado; `POST /customers` e `PUT /customers/{id}` recebem `{"name":"Alfa","document":"123.456.789-00"}`. Documentos são normalizados para letras ASCII maiúsculas e dígitos.
- `GET /products?page=1`, `GET /products/{id}`, `POST /products` e `PUT /products/{id}`. Escrita: `{"name":"Serviço","description":"Mensal","defaultPriceCents":15000,"active":true,"periodicity":"monthly"}`. Listagem e detalhe incluem `id` e os mesmos campos; criação retorna `{"id":"..."}`.
- `GET /customers/{customerId}/subscriptions` e `GET /subscriptions/{id}` retornam `id`, `customerId`, `productId`, `priceCents`, `startDate`, `firstDueDate`, `referenceDay`, `endDate` e `nextDueDate`. O próximo vencimento é o primeiro não emitido a partir da data civil atual da empresa; pode ser `null`.
- `POST /customers/{customerId}/subscriptions` recebe `{"productId":"...","priceCents":12000,"startDate":"2027-01-01","firstDueDate":"2027-01-31","referenceDay":31}` e retorna `201` com `{"id":"..."}`.
- `POST /subscriptions/{id}/end` recebe `{"effectiveDate":"2027-03-31"}` e retorna `204`. O encerramento bloqueia vencimentos na data informada e posteriores, preservando as cobranças já emitidas.
- `POST /subscriptions/{id}/monthly-charges/preview` e `POST /subscriptions/{id}/monthly-charges` recebem `{"competence":"2027-02"}`. Resposta: `{"id":"...","competence":"2027-02","priceCents":12000,"dueDate":"2027-02-28"}`; na prévia inédita `id` é `null`. A emissão inédita retorna `201`, e confirmação repetida retorna `200` com o mesmo identificador, mesmo após arquivamento do cliente. Novas competências de cliente arquivado ou anonimizado retornam `409`. A cobrança usa o valor integral contratado, sem pró-rata.
- `GET /charges?customerId=...&subscriptionId=...&status=0&page=1` combina filtros opcionais antes da paginação. Retorna `id`, `customerId`, `subscriptionId` (nulo para avulsa), `description`, `amount` em reais, `dueDate` e `status`. O detalhe existente permanece em `GET /charges/{id}`.

Leituras exigem autenticação. Produtos são alterados por Owner, Admin ou Finance; cadastro de clientes, vínculos e emissão também aceitam Collector. Requisições inválidas retornam `400` no formato ValidationProblem, registros inacessíveis retornam `404`, e conflitos retornam `409` com `{"error":"..."}`. A autorização pode retornar `401` ou `403`.

## Migração e rollback

A migração normaliza documentos existentes e falha integralmente se dois documentos da mesma empresa se tornarem iguais; concilie os dados antes de reaplicá-la. Ela cria as tabelas e políticas RLS, e adiciona o identificador de vínculo e competência à cobrança. O rollback remove essas tabelas e os identificadores de vínculo/competência das cobranças e não reconstitui a formatação anterior dos documentos; preserve backup antes de aplicá-lo.
