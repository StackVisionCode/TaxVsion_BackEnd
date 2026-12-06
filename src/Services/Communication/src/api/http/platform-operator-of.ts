import type { FastifyRequest } from 'fastify';
import type { PlatformOperator } from '../../application/services/platform-operator-audit.js';
import type { AuthenticatedPrincipal } from '../../infrastructure/jwks/jwt-verifier.js';

/** Operador de la petición para el registro: usuario del JWT, IP (Fastify ya resuelve el proxy) y traza. */
export function operatorOf(request: FastifyRequest, principal: AuthenticatedPrincipal): PlatformOperator {
  return { userId: principal.userId, ip: request.ip, correlationId: request.id };
}
