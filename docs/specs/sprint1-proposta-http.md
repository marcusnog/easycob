# Sprint 1 — proposta inicial de contratos HTTP

Proposta para alinhamento do frontend, ainda não implementada nem estável. O contrato efetivo será publicado com o SHA correspondente antes de integrar telas.

- `GET /tenant/collection-settings` e `PUT /tenant/collection-settings`: antecedência em dias, janela semanal e feriados nacionais, multa e juros, limites de negociação e dias da régua. Leitura autenticada; alteração Owner/Admin. Taxas são percentuais decimais e valores monetários de limites são centavos.
- `GET /portfolios/{id}/collection-settings` retorna configuração efetiva e origem de cada campo; `PUT` aceita sobrescritas anuláveis para desconto, número máximo de parcelas, parcela mínima em centavos e dias da régua. Omissão na carteira herda o tenant; antecedência, horário, fuso, multa e juros não são campos da carteira. Escrita Owner/Admin.
- `POST /negotiations/preview` recebe dívidas e preferências e retorna até três propostas com valor, desconto e parcelas; `POST /negotiations` confirma uma proposta identificada de forma idempotente e retorna acordo e novas parcelas. Limites são reavaliados no servidor. Operações de atendente exigem autenticação e carteira autorizada; o canal público dependerá de sessão OTP.
- `GET /conversations?status=&page=`, `POST /conversations/{id}/claim` e `POST /conversations/{id}/messages` cobrem fila, tomada e conversa por atendente; autenticação e escopo da carteira são obrigatórios.
- `POST /public/{tenantSlug}/otp` inicia verificação por CPF/CNPJ; a resposta não confirma existência de cliente. `POST /public/{tenantSlug}/otp/verify` recebe código e gera sessão curta vinculada ao tenant e cliente. A partir daí o webchat usa essa sessão para o mesmo motor de negociação; sem sessão válida não retorna dívidas. Cinco falhas bloqueiam por quinze minutos.

Para todas as operações: `400` indica validação, `401` sessão ausente ou inválida, `403` papel insuficiente, `404` recurso não acessível, `409` estado conflitante e `429` limite de tentativas. Detalhes de payload, expiração e controle de concorrência serão fixados na implementação.
