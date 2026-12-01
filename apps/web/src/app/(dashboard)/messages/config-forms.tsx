"use client";

import { useActionState, useEffect, useRef, useState } from "react";
import SubmitButton from "@/components/submit-button";
import { createRule, createTemplate, type ActionState } from "./actions";
import { fieldLabel } from "./labels";

type Template = { id: string; name: string; version: number };
type Entry = { key: number; field: string };

const maxFields = 10;
const maxBodyPreview = 1024;

export default function ConfigForms({ templates, fields }: { templates: Template[]; fields: string[] }) {
  const [selected, setSelected] = useState<Entry[]>([]);
  const [announcement, setAnnouncement] = useState("");
  const [toAdd, setToAdd] = useState("");
  const nextKey = useRef(0);
  const addRef = useRef<HTMLSelectElement>(null);
  const pendingFocus = useRef<string | null>(null);
  const listRef = useRef<HTMLOListElement>(null);

  const [templateState, templateAction] = useActionState(async (previous: ActionState, formData: FormData) => {
    const result = await createTemplate(previous, formData);
    if (result?.ok) setSelected([]);
    return result;
  }, null);
  const [ruleState, ruleAction] = useActionState(createRule, null);

  useEffect(() => {
    if (!pendingFocus.current) return;
    listRef.current?.querySelector<HTMLButtonElement>(`[data-focus="${pendingFocus.current}"]:not(:disabled)`)?.focus();
    pendingFocus.current = null;
  }, [selected]);

  function add() {
    if (!toAdd || selected.length >= maxFields) return;
    setSelected(current => [...current, { key: nextKey.current++, field: toAdd }]);
    setAnnouncement(`${fieldLabel(toAdd)} adicionado como {{${selected.length + 1}}}.`);
    setToAdd("");
  }

  function remove(index: number) {
    setAnnouncement(`${fieldLabel(selected[index].field)} removido.`);
    setSelected(current => current.filter((_, i) => i !== index));
    addRef.current?.focus();
  }

  function move(index: number, direction: -1 | 1) {
    const target = index + direction;
    if (target < 0 || target >= selected.length) return;
    setAnnouncement(`${fieldLabel(selected[index].field)} movido para {{${target + 1}}}.`);
    pendingFocus.current = `${selected[index].key}-${direction === -1 ? "up" : "down"}`;
    setSelected(current => {
      const copy = [...current];
      [copy[index], copy[target]] = [copy[target], copy[index]];
      return copy;
    });
  }

  return <div className="grid split">
    <form className="card form" action={templateAction}>
      <h2>Novo template</h2>
      <label>Nome interno<input name="name" required maxLength={120} placeholder="Ex.: lembrete_vencimento" /></label>
      <label>Nome aprovado na Meta<input name="metaTemplateId" required maxLength={512} placeholder="Ex.: cobranca_vencendo" /></label>
      <label>Idioma<input name="language" required maxLength={16} defaultValue="pt_BR" /></label>
      <fieldset className="form" style={{ border: 0, padding: 0, margin: 0, minWidth: 0 }}>
        <legend style={{ padding: 0, marginBottom: "0.4rem", color: "var(--muted)", fontSize: "0.875rem", fontWeight: 600 }}>Campos do template (variáveis)</legend>
        <small className="muted" id="fields-help">Na ordem em que aparecem no texto aprovado na Meta: o primeiro campo preenche {"{{1}}"}, o segundo {"{{2}}"} e assim por diante. Máximo de {maxFields}.</small>
        {selected.length === 0
          ? <p className="muted" style={{ margin: 0 }}>Nenhum campo: a mensagem será enviada sem variáveis.</p>
          : <ol className="field-list" ref={listRef} aria-label="Campos selecionados">
            {selected.map((entry, index) => <li className="field-item" key={entry.key}>
              <span className="field-index">{`{{${index + 1}}}`}</span>
              <span className="field-name" title={entry.field}>{fieldLabel(entry.field)}</span>
              <span className="field-actions">
                <button type="button" className="btn btn-secondary" data-focus={`${entry.key}-up`} disabled={index === 0} onClick={() => move(index, -1)} aria-label={`Mover ${fieldLabel(entry.field)} para cima`}><span aria-hidden="true">↑</span></button>
                <button type="button" className="btn btn-secondary" data-focus={`${entry.key}-down`} disabled={index === selected.length - 1} onClick={() => move(index, 1)} aria-label={`Mover ${fieldLabel(entry.field)} para baixo`}><span aria-hidden="true">↓</span></button>
                <button type="button" className="btn btn-secondary" onClick={() => remove(index)} aria-label={`Remover ${fieldLabel(entry.field)}`}><span aria-hidden="true">✕</span></button>
              </span>
            </li>)}
          </ol>}
        <div className="field-add">
          <label>Adicionar campo
            <select ref={addRef} value={toAdd} onChange={event => setToAdd(event.target.value)} disabled={selected.length >= maxFields} aria-describedby="fields-help">
              <option value="">Selecione</option>
              {fields.map(field => <option key={field} value={field} title={field}>{fieldLabel(field)}</option>)}
            </select>
          </label>
          <button type="button" className="btn btn-secondary" onClick={add} disabled={!toAdd || selected.length >= maxFields}>Adicionar</button>
        </div>
        {selected.length >= maxFields && <small className="muted">Limite de {maxFields} campos atingido.</small>}
        <span className="sr-only" role="status" aria-live="polite">{announcement}</span>
        <input type="hidden" name="parameters" value={JSON.stringify(selected.map(entry => entry.field))} />
      </fieldset>
      <label>Texto aprovado (referência)<textarea name="bodyPreview" rows={4} maxLength={maxBodyPreview} placeholder="Ex.: Olá {{1}}, sua parcela {{2}} vence em {{3}}." /><small>Opcional. Usado apenas para pré-visualizar a mensagem; até {maxBodyPreview} caracteres.</small></label>
      <small className="muted">Repetir o nome interno cria uma nova versão.</small>
      {templateState?.error && <p className="error" role="alert">{templateState.error}</p>}
      {templateState?.ok && <p className="success" role="status">{templateState.ok}</p>}
      <SubmitButton>Criar template</SubmitButton>
    </form>
    <form className="card form" action={ruleAction}>
      <h2>Nova regra</h2>
      <label>Nome<input name="name" required maxLength={120} placeholder="Ex.: Aviso 3 dias antes" /></label>
      <label>Template<select name="messageTemplateId" required defaultValue=""><option value="" disabled>Selecione</option>{templates.map(template => <option key={template.id} value={template.id}>{template.name} · v{template.version}</option>)}</select></label>
      <label>Dias em relação ao vencimento<input name="daysOffset" type="number" min="-365" max="365" defaultValue="-3" required /></label>
      <small className="muted">Use número negativo para avisar antes e positivo para cobrar depois do vencimento.</small>
      {ruleState?.error && <p className="error" role="alert">{ruleState.error}</p>}
      {ruleState?.ok && <p className="success" role="status">{ruleState.ok}</p>}
      <SubmitButton disabled={templates.length === 0}>Criar regra</SubmitButton>
    </form>
  </div>;
}
