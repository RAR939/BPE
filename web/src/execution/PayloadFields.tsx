import type { Definition, JsonObject, JsonValue } from '../shared/api/contracts'

type FieldType = 'string' | 'number' | 'boolean' | 'object' | 'array'
export type Field = { key: string; type: FieldType }
export type FieldValues = Record<string, string>

const labels: Record<string, string> = {
  title: 'Название заявки', description: 'Описание', amount: 'Сумма',
  department: 'Подразделение', approved: 'Решение', authorized: 'Решение', reason: 'Причина',
}
const isObject = (value: unknown): value is JsonObject => value !== null && typeof value === 'object' && !Array.isArray(value)

export function fieldsFor(definition: Definition, setting: 'inputFields' | 'resultFields', nodeId?: string): Field[] {
  const settings = nodeId === undefined
    ? Object.values(definition.nodeSettings).find(node => isObject(node) && Object.hasOwn(node, setting))
    : definition.nodeSettings[nodeId]
  const fields = isObject(settings) && Object.hasOwn(settings, setting) ? settings[setting] : undefined
  return isObject(fields) ? Object.entries(fields).flatMap(([key, type]) =>
    type === 'string' || type === 'number' || type === 'boolean' || type === 'object' || type === 'array'
      ? [{ key, type }] : []) : []
}

export function toPayload(fields: Field[], values: FieldValues): JsonObject {
  return Object.fromEntries(fields.map(({ key, type }): [string, JsonValue] => {
    const raw = Object.hasOwn(values, key) ? values[key] : ''
    if (type === 'string') return [key, raw]
    if (type === 'number' && raw.trim() && Number.isFinite(Number(raw))) return [key, Number(raw)]
    if (type === 'boolean' && (raw === 'true' || raw === 'false')) return [key, raw === 'true']
    if (type === 'object' || type === 'array') {
      try {
        const value: unknown = JSON.parse(raw)
        if (type === 'object' && isObject(value)) return [key, value]
        if (type === 'array' && Array.isArray(value)) return [key, value as JsonValue[]]
      } catch { /* Report the field with the expected type below. */ }
    }
    throw new Error(`Проверьте поле «${labels[key] ?? key}»: ожидается ${type}.`)
  }))
}

export function PayloadFields({ fields, values, onChange, disabled }: {
  fields: Field[]; values: FieldValues; onChange: (key: string, value: string) => void; disabled: boolean
}) {
  if (!fields.length) return <p>Дополнительные поля не нужны.</p>
  return <div className="payload-fields">{fields.map(({ key, type }) => {
    const value = Object.hasOwn(values, key) ? values[key] : ''
    const label = Object.hasOwn(labels, key) ? labels[key] : key
    const update = (event: { target: { value: string } }) => onChange(key, event.target.value)
    const approval = key === 'approved' || key === 'authorized'
    return <label key={key}>{label}
      {type === 'boolean' ? <select aria-label={label} required value={value} onChange={update} disabled={disabled}>
        <option value="">Выберите значение</option>
        <option value="true">{approval ? 'Согласовать' : 'Да'}</option>
        <option value="false">{approval ? 'Отклонить' : 'Нет'}</option>
      </select> : type === 'object' || type === 'array' || key === 'description' || key === 'reason'
        ? <textarea value={value} onChange={update} disabled={disabled} required={type !== 'string'}
            placeholder={type === 'object' ? '{}' : type === 'array' ? '[]' : undefined} />
        : <input type={type === 'number' ? 'number' : 'text'} step={type === 'number' ? 'any' : undefined}
            required={type === 'number'} value={value} onChange={update} disabled={disabled} />}
    </label>
  })}</div>
}
