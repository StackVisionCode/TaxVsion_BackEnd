import 'dotenv/config';
import { z } from 'zod';

/**
 * Config loader con validacion Zod. Falla al arrancar si falta cualquier variable
 * requerida — misma filosofia que el resto del backend (fail-fast en boot).
 * No exportamos process.env directo; todo pasa por este objeto tipado.
 */
const rawEnv = z
  .object({
    NODE_ENV: z.enum(['development', 'test', 'production']).default('development'),
    LOG_LEVEL: z.enum(['fatal', 'error', 'warn', 'info', 'debug', 'trace']).default('info'),
    SERVICE_NAME: z.string().default('communication-service'),

    COMMUNICATION_HTTP_HOST: z.string().default('0.0.0.0'),
    COMMUNICATION_HTTP_PORT: z.coerce.number().int().positive().default(5350),

    COMMUNICATION_DB_CONNECTION: z.string().min(1),
    COMMUNICATION_REDIS_URI: z.string().url(),
    // Debe casar EXACTO con la llave que escribe Auth: InstanceName "taxvision:" del IDistributedCache
    // + prefijo lógico "auth:denylist" → "taxvision:auth:denylist". El sid va sin guiones (formato N).
    COMMUNICATION_SESSION_DENYLIST_PREFIX: z.string().default('taxvision:auth:denylist'),
    // Fail-closed por defecto: si Redis no responde al chequear el denylist,
    // rechazamos la conexion en vez de asumir "no revocado". Flag de emergencia
    // para operar en fail-open temporalmente si un incidente de Redis tumba
    // todas las conexiones nuevas.
    //
    // z.coerce.boolean() NO parsea "true"/"false" como texto — hace Boolean(valor),
    // y CUALQUIER string no vacio (incluido literalmente "false") da true. Con este
    // flag, poner COMMUNICATION_SESSION_DENYLIST_FAIL_CLOSED=false en .env para
    // probar el modo fail-open NO tendria efecto (silenciosamente seguiria en
    // fail-closed) — no esta activo hoy porque la var no esta seteada en ningun
    // .env, pero ver mismo bug ya confirmado en CommunicationTranscriptWorker/src/config.ts
    // (TRANSCRIPT_WORKER_MINIO_USE_SSL, causaba un EPROTO real en runtime).
    COMMUNICATION_SESSION_DENYLIST_FAIL_CLOSED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),

    COMMUNICATION_RABBITMQ_URI: z.string().min(1),
    COMMUNICATION_RABBITMQ_EXCHANGE: z.string().default('taxvision-events'),
    COMMUNICATION_RABBITMQ_QUEUE: z.string().default('communication-events'),
    COMMUNICATION_RABBITMQ_DLQ: z.string().default('communication-events.dlq'),
    // V2-F8-L04: cola del worker de transcripción (la declara el worker; aquí solo se mide).
    COMMUNICATION_TRANSCRIPT_WORKER_QUEUE: z.string().default('communication-transcript-worker'),

    COMMUNICATION_JWT_ISSUER: z.string().default('TaxVision.Auth'),
    COMMUNICATION_JWT_AUDIENCE: z.string().default('TaxVision.Services'),
    COMMUNICATION_JWKS_URI: z.string().url(),
    COMMUNICATION_JWKS_CACHE_MAX_AGE_SECONDS: z.coerce.number().int().positive().default(300),

    COMMUNICATION_TURN_URL: z.string().optional(),
    COMMUNICATION_TURN_STATIC_AUTH_SECRET: z.string().optional(),
    COMMUNICATION_TURN_TTL_SECONDS: z.coerce.number().int().positive().default(300),

    // SFU (mediasoup) — meetings con mas de 4 participantes. `listenIp` es la
    // interfaz local donde escucha cada WebRtcTransport; `announcedIp` es la
    // IP publica que se anuncia en los ICE candidates cuando el server esta
    // detras de NAT (cloud VM tipico). Sin `announcedIp`, `listenIp` debe ser
    // ya la IP publica (deploy con IP directa, sin NAT).
    COMMUNICATION_MEDIASOUP_LISTEN_IP: z.string().default('0.0.0.0'),
    COMMUNICATION_MEDIASOUP_ANNOUNCED_IP: z.string().optional(),
    // Rango SOLO para el modo de respaldo (sin WebRtcServer): un puerto por transport.
    COMMUNICATION_MEDIASOUP_RTC_MIN_PORT: z.coerce.number().int().positive().default(40000),
    COMMUNICATION_MEDIASOUP_RTC_MAX_PORT: z.coerce.number().int().positive().default(49999),
    // 0 = auto (un worker por core disponible, tope 4 en dev para no saturar).
    COMMUNICATION_MEDIASOUP_NUM_WORKERS: z.coerce.number().int().min(0).default(0),
    // WebRtcServer: todos los transports de un worker comparten UN puerto fijo (UDP y TCP con el
    // mismo numero): worker i escucha en PORT_BASE + i. Son los unicos puertos que el compose publica.
    // Mismo patron de parseo que COMMUNICATION_SESSION_DENYLIST_FAIL_CLOSED (z.coerce.boolean no sirve).
    COMMUNICATION_MEDIASOUP_WEBRTC_SERVER_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),
    COMMUNICATION_MEDIASOUP_WEBRTC_SERVER_PORT_BASE: z.coerce
      .number()
      .int()
      .min(1024)
      .max(65000)
      .default(40000),
    // ICE-TCP ademas de UDP (D-57): respaldo para redes que bloquean UDP. Exige reenviar los mismos
    // puertos en TCP en el router.
    COMMUNICATION_MEDIASOUP_ENABLE_TCP: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),

    OTEL_EXPORTER_OTLP_ENDPOINT: z.string().url().optional(),
    OTEL_EXPORTER_OTLP_PROTOCOL: z.enum(['grpc', 'http/protobuf']).default('http/protobuf'),
    OTEL_SERVICE_NAME: z.string().optional(),

    COMMUNICATION_CORS_ORIGINS: z.string().default(''),
    // PlatformSettings (Tenant): de ahí salen los orígenes web de la plataforma para el CORS. El dominio
    // de config solo rige hasta la primera lectura; sin TENANT_BASE_URL no se refresca.
    COMMUNICATION_TENANT_BASE_URL: z.string().url().optional(),
    COMMUNICATION_PLATFORM_BASE_DOMAIN: z.string().default(''),

    // Fase Backend 11 — antes literales inline en cada socket handler; ahora
    // configurables por env sin tocar codigo. Defaults = los valores que ya
    // estaban hardcodeados (sin cambio de comportamiento fuera de .env).
    COMMUNICATION_RATE_LIMIT_CALL_INITIATE_MAX: z.coerce.number().int().positive().default(10),
    COMMUNICATION_RATE_LIMIT_CALL_INITIATE_WINDOW_SECONDS: z.coerce.number().int().positive().default(30),
    COMMUNICATION_RATE_LIMIT_CALL_SIGNAL_MAX: z.coerce.number().int().positive().default(60),
    COMMUNICATION_RATE_LIMIT_CALL_SIGNAL_WINDOW_SECONDS: z.coerce.number().int().positive().default(10),
    COMMUNICATION_RATE_LIMIT_MEETING_CHAT_SEND_MAX: z.coerce.number().int().positive().default(30),
    COMMUNICATION_RATE_LIMIT_MEETING_CHAT_SEND_WINDOW_SECONDS: z.coerce.number().int().positive().default(10),
    COMMUNICATION_RATE_LIMIT_CHAT_SEND_MAX: z.coerce.number().int().positive().default(30),
    COMMUNICATION_RATE_LIMIT_CHAT_SEND_WINDOW_SECONDS: z.coerce.number().int().positive().default(10),
    COMMUNICATION_RATE_LIMIT_CHAT_EDIT_MAX: z.coerce.number().int().positive().default(20),
    COMMUNICATION_RATE_LIMIT_CHAT_EDIT_WINDOW_SECONDS: z.coerce.number().int().positive().default(10),
    COMMUNICATION_RATE_LIMIT_CHAT_REACTION_MAX: z.coerce.number().int().positive().default(30),
    COMMUNICATION_RATE_LIMIT_CHAT_REACTION_WINDOW_SECONDS: z.coerce.number().int().positive().default(60),
    COMMUNICATION_RATE_LIMIT_CHAT_TYPING_MAX: z.coerce.number().int().positive().default(20),
    COMMUNICATION_RATE_LIMIT_CHAT_TYPING_WINDOW_SECONDS: z.coerce.number().int().positive().default(10),
    // "grabando nota de voz…": el cliente re-emite start cada ~12-15s mientras graba; un poco mas
    // holgado que typing para no toparse con el heartbeat.
    COMMUNICATION_RATE_LIMIT_CHAT_VOICE_RECORDING_MAX: z.coerce.number().int().positive().default(30),
    COMMUNICATION_RATE_LIMIT_CHAT_VOICE_RECORDING_WINDOW_SECONDS: z.coerce
      .number()
      .int()
      .positive()
      .default(60),
    // F11 QA gap — build-server.ts (limite HTTP global) y meeting-invitations.route.ts
    // (join-by-token/by-code, publicos) tenian estos numeros literales inline pese a que
    // el docblock de la ruta ya afirmaba que salian de config.rateLimit. Mismos defaults
    // que los literales que reemplazan, sin cambio de comportamiento fuera de .env.
    // Por IP: techo para trafico anonimo y para una oficina entera detras de un NAT (antes 300, que
    // abrir el chat varias veces bastaba para agotar). Por usuario autenticado va aparte (HTTP_USER).
    COMMUNICATION_RATE_LIMIT_HTTP_GLOBAL_MAX: z.coerce.number().int().positive().default(1000),
    COMMUNICATION_RATE_LIMIT_HTTP_GLOBAL_WINDOW_SECONDS: z.coerce.number().int().positive().default(60),
    COMMUNICATION_RATE_LIMIT_HTTP_USER_MAX: z.coerce.number().int().positive().default(600),
    COMMUNICATION_RATE_LIMIT_HTTP_USER_WINDOW_SECONDS: z.coerce.number().int().positive().default(60),
    // RateLimit Fase 7 — subido de 5 a 20/60s para igualar el valor ya sembrado
    // en el catalogo .NET (RateLimitPolicyCatalog.cs, communication.d.meeting_join_by_token) —
    // la discrepancia (Node ten a 5, .NET tenia 20) se detecto al espejar el
    // catalogo en rate-limit-policies.ts; 20 es el valor de negocio correcto.
    COMMUNICATION_RATE_LIMIT_MEETING_JOIN_TOKEN_MAX: z.coerce.number().int().positive().default(20),
    COMMUNICATION_RATE_LIMIT_MEETING_JOIN_TOKEN_WINDOW_SECONDS: z.coerce
      .number()
      .int()
      .positive()
      .default(60),
    COMMUNICATION_RATE_LIMIT_MEETING_JOIN_CODE_MAX: z.coerce.number().int().positive().default(20),
    COMMUNICATION_RATE_LIMIT_MEETING_JOIN_CODE_WINDOW_SECONDS: z.coerce.number().int().positive().default(60),
    // F11 (E-259): invitaciones por persona y ventana, y tope de invitaciones por reunión.
    COMMUNICATION_RATE_LIMIT_MEETING_INVITATIONS_MAX: z.coerce.number().int().positive().default(20),
    COMMUNICATION_RATE_LIMIT_MEETING_INVITATIONS_WINDOW_SECONDS: z.coerce
      .number()
      .int()
      .positive()
      .default(3600),
    // Acción masiva por filtro de la bandeja, por persona y ventana.
    COMMUNICATION_RATE_LIMIT_NOTIFICATIONS_BULK_BY_FILTER_MAX: z.coerce.number().int().positive().default(10),
    COMMUNICATION_RATE_LIMIT_NOTIFICATIONS_BULK_BY_FILTER_WINDOW_SECONDS: z.coerce
      .number()
      .int()
      .positive()
      .default(60),
    COMMUNICATION_MEETING_INVITATIONS_MAX_PER_MEETING: z.coerce
      .number()
      .int()
      .positive()
      .max(5000)
      .default(200),

    COMMUNICATION_PLATFORM_TENANT_ID: z.string().uuid().default('8f58a521-4c25-4d91-9f4e-7ad5df14c001'),
    // V2-F2-L11: registro de acciones de operadores (como PlatformAudit:Enabled de .NET). Solo "false" lo apaga.
    PLATFORM_AUDIT_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value.trim().toLowerCase() !== 'false'),

    // Llamada abierta sin ningún socket en su room durante este tiempo → se cierra como `Abandoned`.
    COMMUNICATION_CALL_ABANDONED_GRACE_SECONDS: z.coerce.number().int().min(30).max(3600).default(120),

    // Fase Backend 5 — invitaciones a meetings. Secreto local HS256, propio de
    // Communication, para el shortLivedJoinTicket del guest (nada que ver con
    // el JWKS RS256 de Auth usado para usuarios con cuenta).
    COMMUNICATION_FRONTEND_BASE_URL: z.string().url().default('http://localhost:5173'),
    COMMUNICATION_JOIN_TICKET_SECRET: z.string().min(32),
    // F3-01 (D-66): clave del texto de las notas de voz (32 bytes en base64), la misma del worker de transcripción.
    COMMUNICATION_TRANSCRIPT_TEXT_KEY: z.string().optional(),
    COMMUNICATION_JOIN_TICKET_TTL_SECONDS: z.coerce.number().int().positive().default(300),
    // El link de invitación va al SUBDOMINIO del tenant ({subdomain}.taxoffix.io), resuelto por
    // M2M contra Auth; el portal del cliente vive bajo este prefijo dentro del subdominio. Solo se usa
    // COMMUNICATION_FRONTEND_BASE_URL como fallback si no se puede resolver el host del tenant.
    COMMUNICATION_PORTAL_PATH_PREFIX: z.string().default('/portal'),

    // Fase Backend 8 — M2M sync HTTP a CloudStorage para validar metadata de
    // grabaciones al attach (bug #245: rechazar files size=0). Reusa el mismo
    // client-id/secret que ya existia en .env para el TranscriptWorker; no hay
    // separacion 1:1 servicio→credencial en este backend, misma politica que
    // Signature/Notification (ver memoria feedback_m2m_config_key_binding).
    COMMUNICATION_SERVICE_AUTH_CLIENT_ID: z.string().default('communication-worker'),
    COMMUNICATION_SERVICE_AUTH_CLIENT_SECRET: z.string().min(1),
    COMMUNICATION_AUTH_BASE_URL: z.string().url().default('http://localhost:5124'),
    COMMUNICATION_CLOUDSTORAGE_BASE_URL: z.string().url().default('http://localhost:5330'),

    // F7 (D-28): recorder server-side (captura por pista + composicion). Vacio = no hay recorder y
    // la grabacion server-side falla con un error explicito (el flag de plataforma decide el modo).
    COMMUNICATION_RECORDER_BASE_URL: z.string().default(''),
    // IP local del PlainTransport hacia el recorder (en Docker 0.0.0.0; en local 127.0.0.1).
    COMMUNICATION_RECORDER_TAP_LISTEN_IP: z.string().default('127.0.0.1'),
    COMMUNICATION_RECORDER_TIMEOUT_MS: z.coerce.number().int().min(500).max(60_000).default(5000),
    // Cada cuanto se repite el pedido de keyframe a las pistas de video ya grabandose (0 = solo al inicio).
    COMMUNICATION_RECORDER_KEYFRAME_INTERVAL_SECONDS: z.coerce.number().int().min(0).max(300).default(5),

    // RateLimit tier-aware — catalogo de multiplicadores por plan (mismo M2M que usa CloudStorage
    // metadata). Activo por default, igual que la flota .NET (RateLimit:EnforceTierQuotas=true en
    // sus appsettings): los sockets tambien escalan por plan. Se puede apagar por env var.
    COMMUNICATION_SUBSCRIPTION_BASE_URL: z.string().url().default('http://localhost:5360'),
    COMMUNICATION_RATE_LIMIT_ENFORCE_TIER_QUOTAS: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),

    // Reconciliacion periodica de la proyeccion CustomerDirectoryEntry contra la fuente
    // autoritativa (internal/customers/reconciliation, cross-tenant M2M). Auto-cura eventos
    // perdidos. Mismo Customer.Api que ya usan otros clientes; local corre en :5263.
    COMMUNICATION_CUSTOMER_BASE_URL: z.string().url().default('http://localhost:5263'),
    COMMUNICATION_CUSTOMER_RECONCILE_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),
    COMMUNICATION_CUSTOMER_RECONCILE_INTERVAL_HOURS: z.coerce.number().int().positive().default(12),
    // F5 avatares — reconciliacion de UserDirectoryEntry contra Auth (internal/users/directory/reconciliation,
    // M2M con COMMUNICATION_AUTH_BASE_URL + la misma credencial de servicio). Defaults = no hace falta tocar compose.
    COMMUNICATION_USER_RECONCILE_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),
    COMMUNICATION_USER_RECONCILE_INTERVAL_HOURS: z.coerce.number().int().positive().default(12),
    // Reconciliacion de CustomerPortalAccount (userId de portal ↔ customerId) contra Auth
    // (internal/users/portal-accounts/reconciliation). Mismo M2M y base URL; defaults, sin tocar compose.
    COMMUNICATION_PORTAL_ACCOUNT_RECONCILE_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),
    COMMUNICATION_PORTAL_ACCOUNT_RECONCILE_INTERVAL_HOURS: z.coerce.number().int().positive().default(12),
    // Zona de cada oficina contra el directorio de Tenant (internal/tenants/directory, M2M con
    // COMMUNICATION_TENANT_BASE_URL). Defaults, sin tocar compose.
    COMMUNICATION_TENANT_TIME_ZONE_RECONCILE_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),
    COMMUNICATION_TENANT_TIME_ZONE_RECONCILE_INTERVAL_HOURS: z.coerce.number().int().positive().default(12),

    COMMUNICATION_NOTIFICATION_READ_RETENTION_DAYS: z.coerce.number().int().positive().default(90),
    COMMUNICATION_NOTIFICATION_UNREAD_RETENTION_DAYS: z.coerce.number().int().positive().default(180),
    COMMUNICATION_NOTIFICATION_PURGE_BATCH_SIZE: z.coerce.number().int().positive().max(5000).default(500),

    // F10 (ADD-08): analitica de plataforma. Latido por proceso en Redis (live/infra), ventana por
    // defecto y tope de rango de las consultas, tope de filas por oficina y enlace opcional a Grafana.
    COMMUNICATION_INSTANCE_HEARTBEAT_SECONDS: z.coerce.number().int().min(5).max(300).default(15),
    COMMUNICATION_ANALYTICS_DEFAULT_RANGE_DAYS: z.coerce.number().int().min(1).max(366).default(30),
    COMMUNICATION_ANALYTICS_MAX_RANGE_DAYS: z.coerce.number().int().min(1).max(3660).default(1100),
    COMMUNICATION_ANALYTICS_TENANTS_MAX_LIMIT: z.coerce.number().int().min(1).max(5000).default(500),
    COMMUNICATION_OBSERVABILITY_GRAFANA_URL: z.string().url().optional(),

    // Puente de in-app por grupo (T3.7): quién crea la fila de la campana para cada grupo de hechos.
    // `Communication` (default, rollback seguro) = este servicio la crea como hasta ahora; `Notification`
    // = la crea Notification (.NET) vía notification.inapp.requested.v1 y este servicio solo hace su
    // realtime propio (proyecciones), sin pushNotification. El dedupe por SourceEventId evita duplicados
    // si ambos corren un instante durante el cambio.
    COMMUNICATION_INAPP_SOURCE_CONNECTORS: z.enum(['Communication', 'Notification']).default('Communication'),
    COMMUNICATION_INAPP_SOURCE_CLOUDSTORAGE_LEGAL: z
      .enum(['Communication', 'Notification'])
      .default('Communication'),
    // C16-b: `blocked_by_policy` migra a Notification con audiencia ByPermission;
    // este flag espeja al grupo CloudStoragePolicy del gate .NET.
    COMMUNICATION_INAPP_SOURCE_CLOUDSTORAGE_POLICY: z
      .enum(['Communication', 'Notification'])
      .default('Communication'),
    COMMUNICATION_INAPP_SOURCE_SUPPORT: z.enum(['Communication', 'Notification']).default('Communication'),

    // Visibilidad por asignacion (P2) — flag GLOBAL de despliegue, espejo del
    // `<Svc>:AssignmentVisibility:Enabled` de los servicios .NET: con ON, un staff
    // que NO ve todo (customers.view_all / PlatformAdmin) solo ve en el picker y en
    // el gate de chat los clientes que tiene ASIGNADOS, en TODOS los tenants. Default
    // OFF para rollout seguro (deploy -> reconciliacion siembra -> encender). El
    // setting por-tenant `restrictCustomerChatToAssignedPreparer` sigue vigente como
    // control independiente (OR): un tenant puede restringir aunque el flag global este OFF.
    // F0-01 (SP-01): encendido sin configuración; apagarlo es una decisión explícita.
    COMMUNICATION_ASSIGNMENT_VISIBILITY_ENABLED: z
      .string()
      .default('true')
      .transform((value) => value === 'true'),

    // portal.calls.use — la palanca por cliente del cajon de accesos. Default OFF a proposito: el
    // permiso recien entra al bundle del rol "Customer Portal" con este despliegue, y hasta que Auth
    // arranque, resincronice ese rol y las proyecciones de los 24 servicios converjan, NINGUN cliente
    // existente lo tiene. Encenderlo antes les quita las llamadas a todos. Secuencia: desplegar Auth
    // -> verificar la proyeccion -> encender esto.
    COMMUNICATION_PORTAL_CALLS_PERMISSION_ENFORCE: z
      .string()
      .default('false')
      .transform((value) => value === 'true'),

    // D-N4: minutos sin leer antes del aviso de "mensajes perdidos" en la campanita. 0 = apagado.
    COMMUNICATION_MISSED_MESSAGES_AFTER_MINUTES: z.coerce.number().int().min(0).max(1440).default(5),

    // D-N30: con la app visible en otra pantalla, el aviso es la insignia y no hay push. 'false' lo vuelve a mandar.
    COMMUNICATION_CHAT_PUSH_SUPPRESS_WHEN_ACTIVE: z
      .string()
      .default('true')
      .transform((value) => value !== 'false'),

    // A6 — gate de modulo: con ON, un tenant cuyo plan no incluye el modulo del permiso recibe 403
    // Authz.ModuleUnavailable. Con OFF (default) el gate sigue midiendo y registrando sin bloquear.
    //
    // Este servicio emite permisos de DOS modulos: `comms` (chat, llamadas, video) y `meetings`
    // (reuniones, que se venden aparte). Por eso hay ademas una lista, espejo del
    // `Authorization:ModuleGate:EnforcedModules` de .NET — sin ella el interruptor encenderia los dos
    // a la vez y no se podria subir el escalon de uno en uno, que es justo lo que pide el plan.
    //
    // Lista vacia = se aplican TODOS los modulos (estado final), igual que en .NET. Las exenciones
    // (notificaciones y soporte) viven en `permission-module-map.ts`, no aca.
    //
    // Rollback: poner el booleano en false y reiniciar; no hace falta redespliegue de codigo.
    COMMUNICATION_MODULE_GATE_ENFORCE: z
      .string()
      .default('false')
      .transform((value) => value === 'true'),
    COMMUNICATION_MODULE_GATE_ENFORCED_MODULES: z
      .string()
      .default('')
      .transform((value) =>
        value
          .split(',')
          .map((module) => module.trim().toLowerCase())
          .filter((module) => module.length > 0),
      ),
  })
  .parse(process.env);

const corsOrigins = rawEnv.COMMUNICATION_CORS_ORIGINS.split(',')
  .map((s) => s.trim())
  .filter(Boolean);

// Fase Backend 11 — fail-closed en produccion: un default vacio silencioso
// terminaria permitiendo cualquier origen (ver build-server.ts, `origin: true`
// cuando `cors.origins` esta vacio) — inaceptable fuera de dev/test. En
// development/test se mantiene permisivo (vacio = allow-all) por conveniencia
// local, igual que siempre.
// Los orígenes de la plataforma (apex, www, app, client) salen de COMMUNICATION_PLATFORM_BASE_DOMAIN /
// PlatformSettings, así que en producción basta con uno de los dos.
if (
  rawEnv.NODE_ENV === 'production' &&
  corsOrigins.length === 0 &&
  rawEnv.COMMUNICATION_PLATFORM_BASE_DOMAIN.trim().length === 0
) {
  throw new Error(
    'COMMUNICATION_CORS_ORIGINS or COMMUNICATION_PLATFORM_BASE_DOMAIN is required when NODE_ENV=production (fail-closed CORS policy).',
  );
}

export const config = {
  env: rawEnv.NODE_ENV,
  isProduction: rawEnv.NODE_ENV === 'production',
  isDevelopment: rawEnv.NODE_ENV === 'development',
  isTest: rawEnv.NODE_ENV === 'test',
  serviceName: rawEnv.SERVICE_NAME,
  logLevel: rawEnv.LOG_LEVEL,

  http: {
    host: rawEnv.COMMUNICATION_HTTP_HOST,
    port: rawEnv.COMMUNICATION_HTTP_PORT,
  },

  database: {
    url: rawEnv.COMMUNICATION_DB_CONNECTION,
  },

  redis: {
    uri: rawEnv.COMMUNICATION_REDIS_URI,
    sessionDenylistPrefix: rawEnv.COMMUNICATION_SESSION_DENYLIST_PREFIX,
    sessionDenylistFailClosed: rawEnv.COMMUNICATION_SESSION_DENYLIST_FAIL_CLOSED,
  },

  rabbitmq: {
    uri: rawEnv.COMMUNICATION_RABBITMQ_URI,
    exchange: rawEnv.COMMUNICATION_RABBITMQ_EXCHANGE,
    queue: rawEnv.COMMUNICATION_RABBITMQ_QUEUE,
    dlq: rawEnv.COMMUNICATION_RABBITMQ_DLQ,
    transcriptWorkerQueue: rawEnv.COMMUNICATION_TRANSCRIPT_WORKER_QUEUE,
  },

  jwt: {
    issuer: rawEnv.COMMUNICATION_JWT_ISSUER,
    audience: rawEnv.COMMUNICATION_JWT_AUDIENCE,
    jwksUri: rawEnv.COMMUNICATION_JWKS_URI,
    jwksCacheMaxAgeSeconds: rawEnv.COMMUNICATION_JWKS_CACHE_MAX_AGE_SECONDS,
  },

  turn: {
    // COMMUNICATION_TURN_URL admite una o varias URLs separadas por coma
    // (ej. "turn:host:3478,turns:host:5349?transport=tcp") — se ofrecen todas
    // como ICE servers distintos con las mismas credenciales HMAC, asi el
    // navegador puede caer a turns: (parece HTTPS, puerto 5349) en redes que
    // bloquean UDP generico pero dejan pasar TLS saliente.
    urls: rawEnv.COMMUNICATION_TURN_URL
      ? rawEnv.COMMUNICATION_TURN_URL.split(',')
          .map((u) => u.trim())
          .filter(Boolean)
      : [],
    staticAuthSecret: rawEnv.COMMUNICATION_TURN_STATIC_AUTH_SECRET,
    ttlSeconds: rawEnv.COMMUNICATION_TURN_TTL_SECONDS,
  },

  mediasoup: {
    listenIp: rawEnv.COMMUNICATION_MEDIASOUP_LISTEN_IP,
    // La env conserva el nombre historico (secret de deploy); mediasoup 3.21 lo llama announcedAddress.
    announcedAddress: rawEnv.COMMUNICATION_MEDIASOUP_ANNOUNCED_IP,
    rtcMinPort: rawEnv.COMMUNICATION_MEDIASOUP_RTC_MIN_PORT,
    rtcMaxPort: rawEnv.COMMUNICATION_MEDIASOUP_RTC_MAX_PORT,
    numWorkers: rawEnv.COMMUNICATION_MEDIASOUP_NUM_WORKERS,
    webRtcServerEnabled: rawEnv.COMMUNICATION_MEDIASOUP_WEBRTC_SERVER_ENABLED,
    webRtcServerPortBase: rawEnv.COMMUNICATION_MEDIASOUP_WEBRTC_SERVER_PORT_BASE,
    enableTcp: rawEnv.COMMUNICATION_MEDIASOUP_ENABLE_TCP,
  },

  otel: {
    endpoint: rawEnv.OTEL_EXPORTER_OTLP_ENDPOINT,
    protocol: rawEnv.OTEL_EXPORTER_OTLP_PROTOCOL,
    serviceName: rawEnv.OTEL_SERVICE_NAME ?? rawEnv.SERVICE_NAME,
  },

  cors: {
    origins: corsOrigins,
  },

  platform: {
    tenantBaseUrl: rawEnv.COMMUNICATION_TENANT_BASE_URL,
    baseDomain: rawEnv.COMMUNICATION_PLATFORM_BASE_DOMAIN,
  },

  // F10 (ADD-08): analitica de plataforma.
  platformAnalytics: {
    heartbeatSeconds: rawEnv.COMMUNICATION_INSTANCE_HEARTBEAT_SECONDS,
    defaultRangeDays: rawEnv.COMMUNICATION_ANALYTICS_DEFAULT_RANGE_DAYS,
    maxRangeDays: rawEnv.COMMUNICATION_ANALYTICS_MAX_RANGE_DAYS,
    tenantsMaxLimit: rawEnv.COMMUNICATION_ANALYTICS_TENANTS_MAX_LIMIT,
    grafanaUrl: rawEnv.COMMUNICATION_OBSERVABILITY_GRAFANA_URL ?? null,
  },

  notificationRetention: {
    readDays: rawEnv.COMMUNICATION_NOTIFICATION_READ_RETENTION_DAYS,
    unreadDays: rawEnv.COMMUNICATION_NOTIFICATION_UNREAD_RETENTION_DAYS,
    batchSize: rawEnv.COMMUNICATION_NOTIFICATION_PURGE_BATCH_SIZE,
  },

  // T3.7 — quién crea la fila de la campana por grupo de hechos.
  inAppSource: {
    connectors: rawEnv.COMMUNICATION_INAPP_SOURCE_CONNECTORS,
    cloudStorageLegal: rawEnv.COMMUNICATION_INAPP_SOURCE_CLOUDSTORAGE_LEGAL,
    cloudStoragePolicy: rawEnv.COMMUNICATION_INAPP_SOURCE_CLOUDSTORAGE_POLICY,
    support: rawEnv.COMMUNICATION_INAPP_SOURCE_SUPPORT,
  },

  rateLimit: {
    callInitiate: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CALL_INITIATE_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CALL_INITIATE_WINDOW_SECONDS,
    },
    callSignal: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CALL_SIGNAL_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CALL_SIGNAL_WINDOW_SECONDS,
    },
    meetingChatSend: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_CHAT_SEND_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_CHAT_SEND_WINDOW_SECONDS,
    },
    chatSend: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_SEND_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_SEND_WINDOW_SECONDS,
    },
    chatEdit: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_EDIT_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_EDIT_WINDOW_SECONDS,
    },
    chatReaction: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_REACTION_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_REACTION_WINDOW_SECONDS,
    },
    chatTyping: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_TYPING_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_TYPING_WINDOW_SECONDS,
    },
    chatVoiceRecording: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_VOICE_RECORDING_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_CHAT_VOICE_RECORDING_WINDOW_SECONDS,
    },
    httpGlobal: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_HTTP_GLOBAL_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_HTTP_GLOBAL_WINDOW_SECONDS,
    },
    httpUser: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_HTTP_USER_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_HTTP_USER_WINDOW_SECONDS,
    },
    meetingJoinByToken: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_JOIN_TOKEN_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_JOIN_TOKEN_WINDOW_SECONDS,
    },
    meetingJoinByCode: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_JOIN_CODE_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_JOIN_CODE_WINDOW_SECONDS,
    },
    meetingInvitationsCreate: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_INVITATIONS_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_MEETING_INVITATIONS_WINDOW_SECONDS,
    },
    notificationsBulkByFilter: {
      maxPerWindow: rawEnv.COMMUNICATION_RATE_LIMIT_NOTIFICATIONS_BULK_BY_FILTER_MAX,
      windowSeconds: rawEnv.COMMUNICATION_RATE_LIMIT_NOTIFICATIONS_BULK_BY_FILTER_WINDOW_SECONDS,
    },
    enforceTierQuotas: rawEnv.COMMUNICATION_RATE_LIMIT_ENFORCE_TIER_QUOTAS,
  },

  platformTenantId: rawEnv.COMMUNICATION_PLATFORM_TENANT_ID.toLowerCase(),

  platformAudit: {
    enabled: rawEnv.PLATFORM_AUDIT_ENABLED,
  },

  calls: {
    abandonedGraceSeconds: rawEnv.COMMUNICATION_CALL_ABANDONED_GRACE_SECONDS,
  },

  moduleGate: {
    enforce: rawEnv.COMMUNICATION_MODULE_GATE_ENFORCE,
    enforcedModules: rawEnv.COMMUNICATION_MODULE_GATE_ENFORCED_MODULES,
  },

  // F3-01 (D-66): clave del texto de las notas de voz.
  voiceNotes: {
    transcriptTextKey: rawEnv.COMMUNICATION_TRANSCRIPT_TEXT_KEY,
  },

  meetingInvitations: {
    frontendBaseUrl: rawEnv.COMMUNICATION_FRONTEND_BASE_URL,
    joinTicketSecret: rawEnv.COMMUNICATION_JOIN_TICKET_SECRET,
    joinTicketTtlSeconds: rawEnv.COMMUNICATION_JOIN_TICKET_TTL_SECONDS,
    portalPathPrefix: rawEnv.COMMUNICATION_PORTAL_PATH_PREFIX,
    // F11 (E-259): tope de invitaciones por reunión.
    maxPerMeeting: rawEnv.COMMUNICATION_MEETING_INVITATIONS_MAX_PER_MEETING,
  },

  serviceAuth: {
    clientId: rawEnv.COMMUNICATION_SERVICE_AUTH_CLIENT_ID,
    clientSecret: rawEnv.COMMUNICATION_SERVICE_AUTH_CLIENT_SECRET,
    authBaseUrl: rawEnv.COMMUNICATION_AUTH_BASE_URL,
  },
  cloudStorage: {
    baseUrl: rawEnv.COMMUNICATION_CLOUDSTORAGE_BASE_URL,
  },
  recorder: {
    baseUrl: rawEnv.COMMUNICATION_RECORDER_BASE_URL.replace(/\/+$/, ''),
    tapListenIp: rawEnv.COMMUNICATION_RECORDER_TAP_LISTEN_IP,
    timeoutMs: rawEnv.COMMUNICATION_RECORDER_TIMEOUT_MS,
    keyframeIntervalSeconds: rawEnv.COMMUNICATION_RECORDER_KEYFRAME_INTERVAL_SECONDS,
  },
  subscription: {
    baseUrl: rawEnv.COMMUNICATION_SUBSCRIPTION_BASE_URL,
  },
  customer: {
    baseUrl: rawEnv.COMMUNICATION_CUSTOMER_BASE_URL,
  },
  customerReconcile: {
    enabled: rawEnv.COMMUNICATION_CUSTOMER_RECONCILE_ENABLED,
    intervalHours: rawEnv.COMMUNICATION_CUSTOMER_RECONCILE_INTERVAL_HOURS,
  },
  userReconcile: {
    enabled: rawEnv.COMMUNICATION_USER_RECONCILE_ENABLED,
    intervalHours: rawEnv.COMMUNICATION_USER_RECONCILE_INTERVAL_HOURS,
  },
  portalAccountReconcile: {
    enabled: rawEnv.COMMUNICATION_PORTAL_ACCOUNT_RECONCILE_ENABLED,
    intervalHours: rawEnv.COMMUNICATION_PORTAL_ACCOUNT_RECONCILE_INTERVAL_HOURS,
  },
  tenantTimeZoneReconcile: {
    enabled: rawEnv.COMMUNICATION_TENANT_TIME_ZONE_RECONCILE_ENABLED,
    intervalHours: rawEnv.COMMUNICATION_TENANT_TIME_ZONE_RECONCILE_INTERVAL_HOURS,
  },
  assignmentVisibility: {
    enabled: rawEnv.COMMUNICATION_ASSIGNMENT_VISIBILITY_ENABLED,
  },
  portalCallsPermission: {
    enforce: rawEnv.COMMUNICATION_PORTAL_CALLS_PERMISSION_ENFORCE,
  },
  chatPush: {
    suppressWhenActive: rawEnv.COMMUNICATION_CHAT_PUSH_SUPPRESS_WHEN_ACTIVE,
  },
  missedMessages: {
    afterMinutes: rawEnv.COMMUNICATION_MISSED_MESSAGES_AFTER_MINUTES,
  },
} as const;

export type AppConfig = typeof config;
