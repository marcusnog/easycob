# Validação dos itens 26 e 27 — PR 5

Frontend base `e2f1b23ced30deb55434edf0457e294037c51bc5`; contrato backend PR 6 `0f21d03ccfb9f030b4a3c8e388758adecefe87e9`. Os checks remotos API e web passaram nesses dois SHAs. As alterações locais posteriores ainda não têm CI remoto.

| Critério | Evidência e situação |
|---|---|
| Conflito de documento e preservação | Chromium headless a 320 px, com resposta 409 simulada: erro visível e campos nome e documento preservados. O aceite anterior também exercitou a API InMemory. |
| Busca além dos 50 primeiros | O relato anterior do PR registra Alfa na segunda página e busca por teclado com API InMemory. Repetição nesta sessão pendente. |
| Produto inativo consultável | Chromium headless com API fictícia: produto inativo aparece no catálogo para os cinco papéis e não aparece no seletor de novos vínculos. |
| Ações por papel | Chromium headless com API fictícia: Owner, Admin e Finance veem ações de cliente, vínculo, mensalidade e catálogo; Collector vê as três primeiras e não altera catálogo; Viewer só consulta. A API continua responsável pela autorização. |
| Erros, carregamento, foco e teclado | Chromium headless: envio de cliente por Enter exibe status e erro, e mantém os campos; conflitos simulados preservam as datas de início, primeiro vencimento e encerramento. Enter abre encerramento mantendo o foco, Tab alcança a data, e Enter em Cancelar devolve foco ao botão. O teste verifica foco visível no envio e ausência de rolagem horizontal em 320 px; a árvore de acessibilidade do Chromium contém `status` com `live=polite` e `alert`. Isso não é teste com leitor de tela, que permanece pendente. |
| Prévia, emissão repetida e preço contratado | O relato anterior do PR registra prévia e cenário Alfa: catálogo R$ 150, contrato R$ 120, janeiro repetido e fevereiro R$ 120 após reajuste para R$ 160, com API InMemory. Repetição interativa nesta sessão pendente. |
| Reabertura, encerramento e histórico | O relato anterior do PR registra encerramento, reabertura e histórico filtrado com API InMemory. Repetição interativa e teste de foco pendentes. |

Lint e typecheck locais passaram após a alteração. O teste `PostgresMonthlyTests` do PR 6 passou (1/1) em PostgreSQL 16 descartável, com migrations aplicadas; o script de invocação terminou com erro de CRLF após o teste, durante a saída. A inspeção confirmou que o contêiner e a rede identificados dessa execução já não existem. Esta evidência não comprova deploy, piloto nem acessibilidade completa. A jornada Alfa da interface com PostgreSQL real permanece pendente.
