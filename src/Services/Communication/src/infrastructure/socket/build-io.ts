import { Server as SocketIoServer, type Socket } from 'socket.io';
import { createAdapter } from '@socket.io/redis-adapter';
import type { Server as HttpServer } from 'node:http';
import { logger } from '../logger/logger.js';
import { redisPub, redisSub } from '../redis/redis-client.js';
import {
  UnauthorizedError,
  verifyAccessToken,
  type AuthenticatedPrincipal,
} from '../jwks/jwt-verifier.js';
import { InvalidJoinTicketError, verifyGuestJoinTicket } from '../jwks/join-ticket.js';
import { socketConnectionsActive } from '../telemetry/metrics.js';
import { isStaffActor } from '../../domain/shared/permissions.js';
import { isAllowedOrigin } from '../http/cors-origins.js';
import {
  BLOCKED_OFFICE_CODE,
  TENANT_EXPORT_ONLY_CODE,
  isBillingBlockedToken,
  isExportOnlyToken,
} from '../../domain/shared/closed-tenant-export.js';

/**
 * `SocketData` es el tercer generic de `Server<S2C, C2S, IE, SocketData>` en
 * Socket.IO. Le pasamos el principal autenticado — Socket.IO garantiza que
 * `socket.data` tenga ese shape. Nunca leemos rol/tenant del handshake.query.
 * Cierra CRIT-18 del legacy.
 */
export interface CommunicationSocketData {
  principal?: AuthenticatedPrincipal;
}

// Los eventos concretos se declaran en cada handler; a nivel de tipo del
// Server aceptamos payloads arbitrarios (validados por Zod en runtime) para
// no acoplar el tipo generico Socket.IO a cada evento del dominio.
export type ServerToClientEvents = Record<string, (...args: unknown[]) => void>;
export type ClientToServerEvents = Record<string, (...args: unknown[]) => void>;
export type InterServerEvents = Record<string, (...args: unknown[]) => void>;

export type CommunicationSocket = Socket<
  ClientToServerEvents,
  ServerToClientEvents,
  InterServerEvents,
  CommunicationSocketData
>;
export type CommunicationIoServer = SocketIoServer<
  ClientToServerEvents,
  ServerToClientEvents,
  InterServerEvents,
  CommunicationSocketData
>;

/**
 * Construye Socket.IO montado en el mismo servidor HTTP (Fastify subyacente),
 * con Redis adapter (cierre CRIT-5) y auth middleware JWKS.
 * Path fijo `/communication/socket.io` — coincide con la ruta YARP del Gateway.
 */
// Fase Backend 11 — graceful drain en SIGTERM (ver shutdown() en main.ts).
// Flag simple, no un EventEmitter: solo un middleware (`io.use`) lo lee, y
// solo `main.ts` lo escribe, una vez, al recibir la señal.
let shuttingDown = false;

export function markShuttingDown(): void {
  shuttingDown = true;
}

export function buildSocketServer(httpServer: HttpServer): CommunicationIoServer {
  const io: CommunicationIoServer = new SocketIoServer<
    ClientToServerEvents,
    ServerToClientEvents,
    InterServerEvents,
    CommunicationSocketData
  >(httpServer, {
    path: '/communication/socket.io',
    transports: ['websocket', 'polling'],
    // Detras de Cloudflare/cloudflared el edge corta las conexiones idle ~15s
    // ("transport close" en bucle → real-time perdido). Con el ping por defecto
    // (25s) pasan 25s sin datos y el proxy la mata. Pingeamos cada 10s para que
    // fluya actividad por debajo de ese umbral y la conexion se mantenga viva;
    // pingTimeout amplio para no cortar por un pong lento.
    pingInterval: 10_000,
    pingTimeout: 20_000,
    // Sin connectionStateRecovery: el redis-adapter no restaura sesiones y lo emitido durante un
    // corte se pierde. Al reconectar, cada cliente vuelve a unirse a sus salas y pide lo que falta
    // (bandeja: GET /communication/notifications/since).
    cors: {
      // Misma política que HTTP: orígenes de la plataforma (PlatformSettings) + los extra de config.
      origin: (origin, cb) => cb(null, isAllowedOrigin(origin)),
      credentials: true,
    },
    // Rechazar frames enormes desde el cliente (chat max ~4 KB por mensaje, WebRTC
    // signaling ~8 KB; damos margen sin permitir DoS).
    maxHttpBufferSize: 1024 * 32,
  });

  io.adapter(createAdapter(redisPub, redisSub));
  logger.info('Socket.IO Redis adapter attached');

  io.use(async (socket, next) => {
    if (shuttingDown) {
      next(new Error('Server.ShuttingDown'));
      return;
    }
    // Aceptamos el token SOLO desde handshake.auth.token, nunca desde query
    // string (fuga en logs) — misma politica que el design doc.
    const token = (socket.handshake.auth?.['token'] ?? '').toString().trim();
    // Fase Backend 5 — path alternativo para guests sin cuenta Auth: en vez
    // de `token` (JWT RS256 real), traen `ticket` (shortLivedJoinTicket
    // HS256 emitido por resolve-invitation-token.ts, ver join-ticket.ts).
    const ticket = (socket.handshake.auth?.['ticket'] ?? '').toString().trim();

    if (!token && !ticket) {
      next(new Error('Auth.MissingToken'));
      return;
    }

    if (ticket) {
      try {
        const principal = await verifyGuestJoinTicket(ticket);
        socket.data.principal = principal;
        // Room de tenant + room de usuario (F6: el userId del guest es su invitationId, un UUID): ahi le
        // llegan el snapshot al admitirlo, `meeting.hand.lowered_by_host` y los avisos dirigidos de la
        // reunion. Sigue fuera de `members`/`staff`: no tiene inbox ni acceso que refrescar.
        await socket.join(`t:${principal.tenantId}`);
        await socket.join(`t:${principal.tenantId}:u:${principal.userId}`);
        next();
      } catch (err) {
        if (err instanceof InvalidJoinTicketError) {
          next(new Error('Auth.InvalidToken'));
          return;
        }
        logger.error({ err }, 'Unexpected guest ticket auth error');
        next(new Error('Auth.InvalidToken'));
      }
      return;
    }

    try {
      const principal = await verifyAccessToken(token);
      // INV-09 §13.6: un token de servicio (M2M) no es una persona; no abre sockets.
      if (principal.actorType === 'Service') {
        next(new Error('Auth.Forbidden'));
        return;
      }
      // V2-F5-L12: el token de solo exportacion de una oficina cerrada no abre sockets.
      if (isExportOnlyToken(principal.raw)) {
        next(new Error(TENANT_EXPORT_ONLY_CODE));
        return;
      }
      // Oficina bloqueada por no pagar: su administrador solo usa la pantalla de bloqueo.
      if (isBillingBlockedToken(principal.raw)) {
        next(new Error(BLOCKED_OFFICE_CODE));
        return;
      }
      socket.data.principal = principal;
      // Room de tenant + de usuario para broadcasts dirigidos.
      await socket.join(`t:${principal.tenantId}`);
      await socket.join(`t:${principal.tenantId}:u:${principal.userId}`);
      // Room de miembros: todos los que llegaron con un token real. Un Guest entra con un ticket de
      // un solo uso y no pasa por aca, asi que nunca recibe `access.changed` (no tiene acceso que
      // refrescar).
      await socket.join(`t:${principal.tenantId}:members`);
      // Room del personal: los broadcasts que nombran clientes, correos o firmas van solo ahi.
      // Un CustomerPortal (y un Guest, que ni llega hasta aca) nunca entra.
      if (isStaffActor(principal.actorType)) {
        await socket.join(`t:${principal.tenantId}:staff`);
      }
      next();
    } catch (err) {
      if (err instanceof UnauthorizedError) {
        next(new Error(err.code));
        return;
      }
      logger.error({ err }, 'Unexpected socket auth error');
      next(new Error('Auth.InvalidToken'));
    }
  });

  io.on('connection', (socket) => {
    const p = socket.data.principal;
    if (!p) {
      socket.disconnect(true);
      return;
    }
    logger.info(
      { sid: socket.id, userId: p.userId, tenantId: p.tenantId, actorType: p.actorType },
      'Socket connected',
    );
    socketConnectionsActive.inc();
    socket.on('disconnect', (reason) => {
      socketConnectionsActive.dec();
      logger.info({ sid: socket.id, userId: p.userId, reason }, 'Socket disconnected');
    });
  });

  return io;
}
