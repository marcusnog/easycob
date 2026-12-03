# Sprint 1 — regras de backend

Critérios: cards 1 a 8 do quadro EasyCob. O contrato de clientes, produtos e mensalidades do PR 6 é a base desta evolução; as regras abaixo foram confirmadas pelo PO em 02/12/2026.

- A geração recorrente ocorre por padrão 5 dias antes do vencimento, configurável por empresa. Dias de referência 29 a 31 permanecem válidos, ajustados ao último dia do mês.
- A régua usa o fuso da empresa: segunda a sexta, 08h–20h, e sábado, 08h–14h; não envia em domingos ou feriados nacionais. Janelas e dias são configuráveis por empresa; fora da janela, reagendar para a próxima.
- Após o vencimento, multa única padrão de 2% sobre o original e juros simples padrão de 1% ao mês, proporcionais aos dias corridos na base de 30 dias. Arredondar somente o total final para dois decimais, meio para cima. Parcelas iguais truncadas em centavos, com a diferença na última.
- Finance consulta todas as carteiras e pode dar baixa e cancelar qualquer dívida. Apenas Owner e Admin criam ou alteram carteiras. Finance responsável por carteira tem nela o mesmo acesso de Collector; Collector acessa somente as próprias.
- OTP de seis dígitos, uso único, validade de dez minutos: template de autenticação WhatsApp ou, sem WhatsApp válido, e-mail. Cinco erros bloqueiam por quinze minutos.
- Negociação padrão: desconto à vista de até 100% da multa e juros, sem desconto no principal; até seis parcelas sem juros adicionais e mínimo de R$ 50 por parcela. A configuração da carteira prevalece sobre a da empresa.

Estas regras são requisitos; a presença deste documento não comprova implementação nem aceite.
