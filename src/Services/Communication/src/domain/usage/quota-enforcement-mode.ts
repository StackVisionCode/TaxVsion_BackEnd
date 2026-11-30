/**
 * Interruptor de las cuotas del servicio (lo cambia el dueño por configuración). `Off` = no se llama al libro;
 * `Measure` = cuenta siempre y registra lo que habría denegado; `Enforce` = deniega.
 */
export const QuotaEnforcementModes = ['Off', 'Measure', 'Enforce'] as const;

export type QuotaEnforcementMode = (typeof QuotaEnforcementModes)[number];

/** Modo de una reserva concreta: `Off` nunca llega al libro. */
export type QuotaReservationMode = Exclude<QuotaEnforcementMode, 'Off'>;
