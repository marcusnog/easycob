const fieldLabels: Record<string, string> = {
  "cliente.nome": "Nome do cliente",
  "empresa.nome": "Nome da empresa",
  "cobranca.descricao": "Descrição da cobrança",
  "cobranca.saldo": "Saldo da cobrança",
  "parcela.numero": "Número da parcela",
  "parcela.valor": "Valor da parcela",
  "parcela.vencimento": "Vencimento da parcela",
  "parcela.dias_atraso": "Dias de atraso da parcela",
};

const cancelReasonLabels: Record<string, string> = {
  "opt-out": "Cliente pediu para não receber",
  "no-opt-in": "Cliente sem autorização para WhatsApp",
  "charge-cancelled": "Cobrança cancelada",
  "charge-paid": "Cobrança já paga",
  "installment-paid": "Parcela já paga",
  "customer-archived": "Cliente arquivado",
  "duplicate": "Já enviada recentemente ou pendente",
};

export const fieldLabel = (field: string) => fieldLabels[field] ?? field;
export const cancelReasonLabel = (reason: string) => cancelReasonLabels[reason] ?? reason;
