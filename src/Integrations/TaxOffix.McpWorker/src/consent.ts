import type { ConsentDescription } from '@cloudflare/workers-oauth-provider';
import { CLIENTS_SCOPE, PROFILE_SCOPE } from './config.ts';

const escape = (s: string) => s.replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);

/** Los nombres y dominios de clientes son datos externos, nunca HTML confiable. */
export function consentPage(details: ConsentDescription, handle: string, officeSlug = ''): string {
  const permissions: Record<string, string> = {
    [PROFILE_SCOPE]: 'Read your name and office identity',
    [CLIENTS_SCOPE]: 'Search client names and identifiers visible to you',
  };
  return `<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Connect TaxOffix</title><style>body{font:16px system-ui;color:#17233b;background:#f6f7fb;margin:0;padding:24px}main{max-width:560px;margin:48px auto;background:white;border-radius:16px;padding:24px}h1{font-size:24px}p,li{line-height:1.6}button{padding:12px 16px;margin:8px 8px 0 0;border-radius:8px;border:1px solid #ccc;cursor:pointer}button[value=approve]{background:#17233b;color:white}label{display:block;margin:12px 0}code{overflow-wrap:anywhere}</style>
<main><h1>Connect ${escape(details.clientName)} to TaxOffix</h1>

<p>${details.clientDomain ? `Client domain: <strong>${escape(details.clientDomain)}</strong>` : 'The application name is self-reported and has not been verified.'}</p>
<p>Authorization will return to <strong>${escape(details.redirectHost)}</strong>.</p>
${details.redirectIsLoopback ? '<p>Only continue if you just started connecting an application on this computer.</p>' : ''}
<p>This connection can only read the selected information. It cannot change records or access tax documents. It expires with your current CRM access token, within 15 minutes.</p>
<form method="post" action="/authorize"><input type="hidden" name="handle" value="${escape(handle)}">
<label>Office subdomain <input name="office" value="${escape(officeSlug)}" required maxlength="63" pattern="[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?" autocomplete="organization">.taxoffix.io</label>
<p>Use the office where you sign in. The session must belong to that office.</p>
${details.scope.map(scope => `<label><input type="checkbox" name="scope" value="${escape(scope)}" checked> ${escape(permissions[scope] ?? scope)}</label>`).join('')}
<button name="decision" value="approve">Continue to your office</button><button name="decision" value="deny">Cancel</button></form></main></html>`;
}
