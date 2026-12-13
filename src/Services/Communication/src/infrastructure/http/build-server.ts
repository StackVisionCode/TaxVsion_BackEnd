import Fastify, { type FastifyInstance } from 'fastify';
import cors from '@fastify/cors';
import helmet from '@fastify/helmet';
import sensible from '@fastify/sensible';
import { config } from '../config.js';
import { logger } from '../logger/logger.js';
import { CORRELATION_HEADER, normalizeCorrelationId } from '../../domain/shared/correlation.js';
import { metricsRegistry, httpRequestsTotal, httpRequestDurationSeconds, routeLabelOf } from '../telemetry/metrics.js';
import { sendRateLimited } from './rate-limit-rejection.js';
import { globalHttpRateLimitApplies } from './global-http-rate-limit.js';
import { registerHttpErrorHandler } from './http-error-handler.js';
import { registerHealthRoutes } from '../../api/http/routes/health.route.js';
import { registerAuthPlugin } from '../../api/http/plugins/auth.plugin.js';
import { registerConversationRoutes } from '../../api/http/routes/conversations.route.js';
import { registerOfficeExportRoutes } from '../../api/http/routes/office-export.route.js';
import { registerCallRoutes } from '../../api/http/routes/calls.route.js';
import { registerMeetingRoutes } from '../../api/http/routes/meetings.route.js';
import { registerRecordingRoutes } from '../../api/http/routes/recordings.route.js';
import { registerMeetingInvitationRoutes } from '../../api/http/routes/meeting-invitations.route.js';
import { registerDirectoryRoutes } from '../../api/http/routes/directory.route.js';
import { registerNotificationRoutes } from '../../api/http/routes/notifications.route.js';
import { registerSupportRoutes } from '../../api/http/routes/support.route.js';
import { registerSettingsRoutes } from '../../api/http/routes/settings.route.js';
import { registerAdminSettingsRoutes } from '../../api/http/routes/admin-settings.route.js';
import { registerQuotaPolicyRoutes } from '../../api/http/routes/quota-policy.route.js';
import { registerPreferencesRoutes } from '../../api/http/routes/preferences.route.js';
import { registerMediaPolicyRoutes } from '../../api/http/routes/media-policy.route.js';
import { registerAnalyticsRoutes } from '../../api/http/routes/analytics.route.js';
import { registerAdminAnalyticsRoutes } from '../../api/http/routes/admin-analytics.route.js';
import { registerAdminRecordingOperationsRoutes } from '../../api/http/routes/admin-recording-operations.route.js';
import { registerWorkRoutes } from '../../api/http/routes/work.route.js';
import { registerFileRoutes } from '../../api/http/routes/files.route.js';
import type { AppContainer } from '../container.js';
import { isAllowedOrigin } from './cors-origins.js';

/**
 * Fastify sin batteries incluidas mas alla de lo estrictamente necesario para
 * Fase 0: health checks, CORS, helmet, rate limit, correlation, auth JWKS.
 * Cada plugin nuevo (Zod TypeProvider, routes de dominio) llegara en su fase.
 */
export async function buildHttpServer(container: AppContainer): Promise<FastifyInstance> {
  // `loggerInstance: logger` (pino.Logger concreto) hace que Fastify infiera
  // FastifyInstance<..., Logger> en vez de FastifyInstance<..., FastifyBaseLogger>.
  // Bajo exactOptionalPropertyTypes (tsconfig.json) esos dos tipos dejan de ser
  // mutuamente asignables por varianza de parametros en route(), aunque en
  // runtime el logger pasado SI implementa FastifyBaseLogger (es su superset).
  // El cast widening es solo para TS; no cambia el logger real que usa Fastify.
  const app = Fastify({
    loggerInstance: logger,
    disableRequestLogging: false,
    trustProxy: true,
    genReqId: (req) => normalizeCorrelationId(req.headers[CORRELATION_HEADER] as string | undefined),
    requestIdHeader: CORRELATION_HEADER,
    requestIdLogLabel: 'correlationId',
  }) as unknown as FastifyInstance;

  await app.register(sensible);
  registerHttpErrorHandler(app);
  await app.register(helmet, { global: true });
  await app.register(cors, {
    // Orígenes de la plataforma (PlatformSettings) + los extra de config. El allow-all sin ninguno de
    // los dos solo es alcanzable en development/test: config.ts revienta al boot en producción.
    origin: (origin, cb) => cb(null, isAllowedOrigin(origin)),
    credentials: true,
  });
  // RateLimit Fase 7 — reemplaza @fastify/rate-limit (in-memory, contado
  // por-instancia) por el mismo contador atomico Redis que ya usan los sockets
  // desde Fase 0.4 (ver HttpRateLimiter). onRequest corre antes que cualquier
  // preHandler de ruta, asi que las 2 rutas publicas (join-by-token/by-code)
  // pasan primero por este gate generico por IP y despues por su propio gate
  // mas estricto por token/shortCode (meeting-invitations.route.ts).
  // Limite por IP (trafico anonimo y techo por oficina); el de cada usuario autenticado lo aplica el
  // plugin de auth. La IP sale de CF-Connecting-IP, que el Gateway siempre reescribe con la real; el
  // X-Real-IP que se leia antes lo manda el propio cliente, asi que se podia falsear para saltarse esto.
  app.addHook('onRequest', async (req, reply) => {
    const forwardedIp = req.headers['cf-connecting-ip'] as string | undefined;
    if (!globalHttpRateLimitApplies(req.url, forwardedIp)) return;
    const ip = forwardedIp ?? req.ip;
    const decision = await container.httpRateLimiter.allow({
      key: `comm:rl:http.global:${ip}`,
      policy: 'communication.global_http_ip',
      maxPerWindow: config.rateLimit.httpGlobal.maxPerWindow,
      windowSeconds: config.rateLimit.httpGlobal.windowSeconds,
    });
    if (!decision.allowed) {
      return sendRateLimited(reply, decision.retryAfterSeconds, 'communication.global_http_ip');
    }
  });

  // Fase Backend 11 — metricas OTel reales (prom-client, antes instalado sin
  // usar). `routeOptions.url` es el patron de ruta ("/communication/conversations/:id"),
  // no la URL cruda — evita cardinalidad explosiva por UUIDs en el path label.
  app.addHook('onRequest', async (req) => {
    (req as unknown as { metricsStartHrTime: bigint }).metricsStartHrTime = process.hrtime.bigint();
  });
  app.addHook('onResponse', async (req, reply) => {
    const route = routeLabelOf(req.routeOptions?.url);
    const status = String(reply.statusCode);
    const method = req.method;
    httpRequestsTotal.labels(method, route, status).inc();
    const start = (req as unknown as { metricsStartHrTime?: bigint }).metricsStartHrTime;
    if (start !== undefined) {
      const seconds = Number(process.hrtime.bigint() - start) / 1e9;
      httpRequestDurationSeconds.labels(method, route, status).observe(seconds);
    }
  });

  // Envia el CorrelationId siempre en la respuesta.
  app.addHook('onSend', async (req, reply) => {
    reply.header(CORRELATION_HEADER, req.id);
  });

  await app.register(registerAuthPlugin, {
    httpRateLimiter: container.httpRateLimiter,
    userRateLimit: config.rateLimit.httpUser,
  });
  await app.register(registerHealthRoutes);
  // Sin auth, mismo criterio que /health — scrape interno (Prometheus), no
  // expone datos de tenant/usuario, solo contadores agregados del proceso.
  app.get('/metrics', async (_request, reply) => {
    reply.header('Content-Type', metricsRegistry.contentType);
    return reply.send(await metricsRegistry.metrics());
  });
  await registerConversationRoutes(app, container);
  await registerOfficeExportRoutes(app, container);
  await registerCallRoutes(app, container);
  await registerMeetingRoutes(app, container);
  await registerRecordingRoutes(app, container);
  await registerMeetingInvitationRoutes(app, container);
  await registerDirectoryRoutes(app, container);
  await registerNotificationRoutes(app, container);
  await registerSupportRoutes(app, container);
  await registerWorkRoutes(app, container);
  await registerFileRoutes(app, container);
  await registerSettingsRoutes(app, container);
  await registerAdminSettingsRoutes(app, container);
  await registerQuotaPolicyRoutes(app, container);
  await registerPreferencesRoutes(app, container);
  await registerMediaPolicyRoutes(app, container);
  await registerAnalyticsRoutes(app, container);
  await registerAdminAnalyticsRoutes(app, container, config.platformAnalytics);
  await registerAdminRecordingOperationsRoutes(app, container);

  return app;
}
