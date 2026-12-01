# ADR 0006: Emissão de cobranças de assinatura pelo worker

Status: aceito

Decisão: as cobranças de assinatura são emitidas por um job periódico no worker, executado de hora em hora, com escopo próprio por tenant. Cada ciclo é protegido por índice único, de modo que reexecução ou concorrência não gera segunda cobrança. A decisão descarta um agendador externo e uma mensagem SQS com atraso.

Motivo: o `PLANEJAMENTO.md` (§9) pede baixo custo e nenhuma infraestrutura nova no MVP; o worker já executa jobs periódicos, como o `OverdueUpdater`. O SQS limita o atraso de uma mensagem a 15 minutos, o que não serve para agendar ciclos mensais.

Consequências:

- A cobrança pode aparecer até 1 hora após o horário em que se tornou elegível (`LeadDays` dias antes do vencimento).
- Ciclos perdidos por indisponibilidade do worker são emitidos na execução seguinte, um por ciclo, com o vencimento original.
- A idempotência depende do índice único por ciclo no PostgreSQL. Os testes usam EF InMemory, que não aplica o índice; unicidade e concorrência ainda não têm teste de integração em PostgreSQL real.
- Não há token de concorrência na assinatura: pausa ou cancelamento simultâneo ao job segue "última escrita vence", com janela de milissegundos.
