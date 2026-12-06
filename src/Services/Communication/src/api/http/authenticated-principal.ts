import type { FastifyRequest } from 'fastify';
import type { AuthenticatedPrincipal } from '../../infrastructure/jwks/jwt-verifier.js';

/** Principal de una ruta con `preHandler: [app.authenticate]`; el hook ya lo dejó puesto. */
export function authenticatedPrincipal(request: FastifyRequest): AuthenticatedPrincipal {
  return request.principal as AuthenticatedPrincipal;
}
