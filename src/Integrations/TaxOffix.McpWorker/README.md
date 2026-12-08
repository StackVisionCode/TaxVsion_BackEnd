# TaxOffix MCP — conexión multi-tenant de solo lectura

Worker remoto MCP con Streamable HTTP y OAuth 2.1/PKCE. No cambia Auth, Gateway,
contenedores ni esquema de base de datos. El conector autorizado se publica en
`https://mcp.taxoffix.io/mcp` con `ENABLED=true`, KV exclusivo y dominio personalizado.
`workers.dev` y las URLs de preview permanecen desactivados. Cloudflare Builds usa
la rama aislada `codex/mcp-tool-discovery` y el directorio de esta integración; el pipeline de contenedores sigue
reservado a `main`. Para retirar el conector, establecer `ENABLED=false` y desplegar.

## Comportamiento

1. El cliente IA registra su callback y pide autorización en `/authorize`, con
   `resource=https://mcp.taxoffix.io/mcp` y PKCE S256.
2. El usuario ve la aplicación, su dominio/callback y los permisos solicitados.
3. El usuario indica el subdominio de su oficina en el consentimiento. Después
   de aprobar, vuelve a `https://<oficina>.taxoffix.io/mcp-connect.html`.
   Esa página necesita su sesión habitual de esa oficina y otro clic explícito. No
   solicita contraseña, no inicia una sesión nueva y no lee el refresh token.
4. El Worker comprueba cookie HttpOnly/estado del navegador, firma RS256,
   issuer/audience/expiración, actor, restricciones del JWT y `/auth/me` en el host
   de la oficina. Solo admite TenantAdmin y TenantEmployee del tenant autorizado.
5. La librería oficial emite un token MCP distinto del JWT del CRM, ligado al
   recurso y scopes aprobados. Los props con el JWT upstream se guardan cifrados
   por la librería. Nunca se devuelve ese JWT al cliente IA.

El endpoint es compartido: `https://mcp.taxoffix.io/mcp`. No hay una oficina global
ni una lista fija de tenants: Auth debe reconocer el tenant y la sesión al
completar la conexión. Solo se admiten subdominios de oficinas de `taxoffix.io`,
no hosts de infraestructura, URLs externas ni dominios personalizados.
La oficina seleccionada queda ligada al estado de un solo uso, a la cookie del
navegador y a la concesión cifrada. Se validan firma, tenant_id, usuario y el
subdominio devuelto por `/auth/me`. Cada llamada usa la oficina de la concesión;
los argumentos MCP no pueden sustituir tenant, origen, token o usuario.
CORS refleja únicamente el origen exacto de una oficina válida, nunca `*`.
La CSP del formulario permite redirecciones a oficinas bajo el dominio controlado
y al callback validado de la aplicación; los destinos se validan en servidor.

Scopes y herramientas:

| Scope | Herramienta | Datos |
|---|---|---|
| `taxoffix:profile:read` (mínimo) | `get_current_profile` | Identificador/nombre de usuario y oficina |
| `taxoffix:clients:read` (opcional) | `search_clients` | Identificador, nombre, tipo y estado; hasta 50 por página |

La búsqueda usa `POST /customers/search` (lectura), para no poner términos con
PII en URLs. La proyección elimina email, teléfono y campos fiscales aunque el
backend los devuelva. El cliente no puede elegir URL, cabeceras, tenant, método,
campos de proyección ni endpoints de escritura. El Gateway y Customer conservan
sus validaciones de tenant, usuario, sesión, permisos y cartera de clientes.

## Descubrimiento de herramientas

El catálogo autenticado anuncia siempre `get_current_profile` y `search_clients`,
con sus permisos en `_meta.securitySchemes`. Descubrir una herramienta no concede
permiso para ejecutarla: cada llamada comprueba el scope antes de consultar el
Gateway. Si falta `taxoffix:clients:read`, se devuelve un desafío OAuth de ampliación
de permisos; una sesión upstream vencida solicita volver a conectar. El catálogo
no incluye registros ni datos de usuarios. El PR de integración permanece pendiente.

## Límite deliberado del piloto

No se delega el refresh token de la sesión web: compartirlo/rotarlo podría cerrar
la sesión del CRM. No hay `offline_access` ni refresh tokens MCP. El acceso dura
como máximo 15 minutos, o hasta el vencimiento del access token actual menos 5
segundos. Con menos de 65 segundos disponibles se requiere renovar la sesión y
repetir el consentimiento. Logout/revocación/bloqueos se siguen verificando en
las APIs upstream. La renovación duradera requiere una futura concesión
delegada de Auth independiente de la sesión web; no ampliar esta versión
guardando el refresh token del navegador.

## Validación reproducible

Desde este directorio, con Node 24:

```sh
npm ci
npm run typecheck
npm test
npm run test:integration
```

La integración ejecuta el Worker real en Miniflare con KV y un Gateway simulado,
claves efímeras y registros ficticios. Cubre consentimiento, PKCE, cookies,
replay, canje OAuth, scopes, llamadas MCP y revocación upstream. No representa
una prueba contra producción. No requiere secretos de producción.

El PR complementario de `TaxVsion_Front` añade la página de consentimiento y
cabeceras Nginx aisladas. Validarla con:

```sh
node --test scripts/mcp-connect.test.mjs
```

## Activación (después de revisar y autorizar el acceso externo)

1. Publicar los archivos `public/mcp-connect.*` y `nginx.conf` del PR del frontend
   usando su pipeline habitual. Verificar MIME, no-store, CSP y X-Frame-Options.
2. Crear un namespace KV exclusivo de este Worker y sustituir el placeholder de
   `wrangler.jsonc`; no reutilizar datos de otro servicio.
3. Desplegar inicialmente con `ENABLED=false`, sin rutas públicas. La cuenta
   está fijada explícitamente en la configuración.
4. Verificar en el entorno real issuer/audience/JWKS y acceso Worker→Gateway.
   Si Access exige un service token, configurarlo como secreto con permisos
   mínimos para ese recorrido; no publicar `/auth/service-token` ni compartir
   claves RSA privadas. Ese token no sustituye al JWT del usuario.
5. Añadir un Custom Domain del Worker para `mcp.taxoffix.io` y habilitarlo tras
   autorización. No apuntarlo a la VM ni crear una ruta nueva del túnel.
6. La regla WAF existente permite DO/US/ES solamente. Este código NO la modifica.
   Probar el origen real de cliente y subrequests antes de activar conexiones.
   Si alguno queda bloqueado, diseñar una excepción autenticada mínima y
   aprobarla aparte; nunca confiar solo en una cabecera inventada por el cliente.
7. Conectar un cliente MCP al endpoint `/mcp`, solicitar ambos scopes si necesita
   buscar clientes y completar el consentimiento en la oficina seleccionada. Verificar con una
   cuenta sin `customers.view` que el Gateway devuelve 403.

No hay un plugin publicado para ningún proveedor. Cada cliente con OAuth/MCP
compatible se configura por separado. Sus datos visibles dependerán de los
scopes y permisos del usuario, y del bloqueo geográfico vigente.

## Operación y retirada

No se registran cuerpos, bearers ni términos de búsqueda; observabilidad del
Worker desactivada. Hay límites de tamaño/tiempo, límite por IP y por usuario,
no-store, comprobación de Origin y no se siguen redirects upstream.

Para retirar el acceso: `ENABLED=false`, desplegar y retirar el Custom Domain.
Se puede cerrar la sesión CRM para invalidar el acceso upstream. No borrar el
KV para desactivar temporalmente el servicio. Los cambios del frontend pueden
revertirse por su PR sin afectar otras rutas.

Referencias: [Workers OAuth Provider](https://github.com/cloudflare/workers-oauth-provider),
[SDK MCP](https://github.com/modelcontextprotocol/typescript-sdk),
[Cloudflare MCP](https://developers.cloudflare.com/agents/model-context-protocol/).
