/** Devuelve el valor si existe; si es null o undefined, la prueba falla con un mensaje claro. */
export function defined<T>(value: T): NonNullable<T> {
  if (value === null || value === undefined) {
    throw new Error(`Expected a value but got ${String(value)}.`);
  }
  return value;
}
