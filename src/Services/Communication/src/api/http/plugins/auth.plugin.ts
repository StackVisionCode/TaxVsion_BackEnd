import type { FastifyInstance, FastifyReply, FastifyRequest } from 'fastify';
import fp from 'fastify-plugin';
import {
  UnauthorizedError,
  verifyAccessToken,
  type AuthenticatedPrincipal,
} from '../../../infrastructure/jwks/jwt-verifier.js';
import type { HttpRateLimiter } from '../../../infrastructure/redis/http-rate-limiter.js';
import { sendRateLimited } from '../../../infrastructure/http/rate-limit-rejection.js';
import { isFileLibraryRoute } from '../../../infrastructure/http/global-http-rate-limit.js';
import { errorBody } from '../../../domain/shared/result.js';
import {
  TENANT_EXPORT_ONLY_CODE,
  TENANT_EXPORT_ONLY_MESSAGE,
  isClosedTenantExportRoute,
  EXPORT_RELEASE_REQUIRED_CODE,
  EXPORT_RELEASE_REQUIRED_MESSAGE,
  isExportOnlyToken,
  isExportReleasedToken,
} from '../../../domain/shared/closed-tenant-export.js';

declare module 'fastify' {
  interface FastifyRequest {
    principal?: AuthenticatedPrincipal;
  }
  interface FastifyInstance {
    authenticate: (request: FastifyRequest, reply: FastifyReply) => Promise<void>;
  }
}

export const USER_HTTP_RATE_LIMIT_POLICY = 'communication.user_http';
// Biblioteca de archivos: cupo propio por usuario (mismos números), para no gastar el que usa el chat.
export const FILES_HTTP_RATE_LIMIT_POLICY = 'communication.files_http';

export interface AuthPluginOptions {
  readonly httpRateLimiter: HttpRateLimiter;
  readonly userRateLimit: { readonly maxPerWindow: number; readonly windowSeconds: number };
}

/**
 * Plugin de autenticacion HTTP. Se registra como decorador `authenticate` y se
 * agrega al `preHandler` de las rutas privadas:
 *
 *   app.get('/x', { preHandler: [app.authenticate] }, handler);
 *
 * NUNCA lee actor/rol del body/query — solo del JWT firmado por Auth (JWKS).
 * Cierra CRIT-18 del legacy (`isDepartmentMember` desde query).
 *
 * Rechaza `actor_type=Service`: todas las rutas de este servicio son de un actor humano y
 * resuelven datos a partir del `sub` del token. Un token M2M trae un `sub` sintetico derivado del
 * clientId y permisos estaticos del registro en Auth, asi que entraria a rutas de usuario con una
 * identidad que no corresponde a nadie. Communication no expone rutas M2M.
 *
 * Tambien aplica la cuota HTTP por usuario. Va aca y no en el onRequest global porque recien aca
 * la identidad esta verificada: con el `sub` sin verificar, cualquiera podria forjarlo y agotarle
 * el cupo a otro usuario. El limite global por IP sigue cubriendo el trafico anonimo.
 */
async function authPlugin(app: FastifyInstance, options: AuthPluginOptions): Promise<void> {
  app.decorate(
    'authenticate',
    async function authenticate(request: FastifyRequest, reply: FastifyReply): Promise<void> {
      const header = request.headers.authorization;
      if (!header || !header.startsWith('Bearer ')) {
        await reply.code(401).send({ code: 'Auth.MissingBearer', message: 'Missing Bearer token.' });
        return;
      }
      const token = header.slice('Bearer '.length).trim();
      let principal: AuthenticatedPrincipal;
      try {
        principal = await verifyAccessToken(token);
      } catch (err) {
        if (err instanceof UnauthorizedError) {
          await reply.code(401).send(errorBody(err));
          return;
        }
        request.log.error({ err }, 'Unexpected auth error');
        await reply.code(401).send({ code: 'Auth.InvalidToken', message: 'Access token could not be verified.' });
        return;
      }
      if (principal.actorType === 'Service') {
        await reply
          .code(403)
          .send({ code: 'Auth.Forbidden', message: 'Machine-to-machine tokens cannot call this API.' });
        return;
      }
      // V2-F5-L12: el token de solo exportacion solo entra a las rutas del inventario.
      if (isExportOnlyToken(principal.raw) && !isClosedTenantExportRoute(request.method, request.routeOptions.url)) {
        await reply.code(403).send({ code: TENANT_EXPORT_ONLY_CODE, message: TENANT_EXPORT_ONLY_MESSAGE });
        return;
      }
      if (isExportOnlyToken(principal.raw) && !isExportReleasedToken(principal.raw)) {
        await reply.code(403).send({ code: EXPORT_RELEASE_REQUIRED_CODE, message: EXPORT_RELEASE_REQUIRED_MESSAGE });
        return;
      }
      request.principal = principal;

      const files = isFileLibraryRoute(request.url);
      const policy = files ? FILES_HTTP_RATE_LIMIT_POLICY : USER_HTTP_RATE_LIMIT_POLICY;
      const decision = await options.httpRateLimiter.allow({
        key: `comm:rl:${files ? 'http.files' : 'http.user'}:${principal.tenantId}:${principal.userId}`,
        policy,
        maxPerWindow: options.userRateLimit.maxPerWindow,
        windowSeconds: options.userRateLimit.windowSeconds,
      });
      if (!decision.allowed) {
        await sendRateLimited(reply, decision.retryAfterSeconds, policy);
      }
    },
  );
}

export const registerAuthPlugin = fp(authPlugin, {
  name: 'communication-auth',
});
