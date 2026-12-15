import {
  AngularNodeAppEngine,
  createNodeRequestHandler,
  isMainModule,
  writeResponseToNodeResponse,
} from '@angular/ssr/node';
import express from 'express';
import { join } from 'node:path';

const browserDistFolder = join(import.meta.dirname, '../browser');

const app = express();
const angularApp = new AngularNodeAppEngine();

app.disable('x-powered-by');

/**
 * Security headers on every answer. No other site may show these pages in a frame, which keeps the app
 * approval page (/planner/connect) from being clicked through in a hidden frame. HTTPS is remembered for a
 * year. Firebase's sign-in popup needs window.opener, so Cross-Origin-Opener-Policy is left alone.
 */
app.use((_req, res, next) => {
  res.set({
    'Content-Security-Policy': "frame-ancestors 'none'; base-uri 'self'; object-src 'none'",
    'X-Frame-Options': 'DENY',
    'Strict-Transport-Security': 'max-age=31536000; includeSubDomains',
    'X-Content-Type-Options': 'nosniff',
    'Referrer-Policy': 'strict-origin-when-cross-origin',
    'Permissions-Policy': 'camera=(), microphone=(), geolocation=(), payment=()',
  });
  next();
});

/** Where the .NET API runs. The browser only talks to this server, which forwards /api. */
const apiUrl = (process.env['API_URL'] ?? 'http://localhost:5080').replace(/\/$/, '');

/**
 * On Cloud Run the API is private and only accepts calls from this service's identity. Its ID
 * token goes in X-Serverless-Authorization, so the user's Firebase token keeps the Authorization
 * header. Unset locally, where the API is reached directly.
 */
const apiAudience = process.env['API_AUDIENCE'];
let serviceToken: { value: string; expiresAt: number } | undefined;

async function getServiceToken(): Promise<string | undefined> {
  if (!apiAudience) return undefined;
  if (serviceToken && serviceToken.expiresAt > Date.now()) return serviceToken.value;
  const res = await fetch(
    'http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/identity?audience=' +
      encodeURIComponent(apiAudience),
    { headers: { 'Metadata-Flavor': 'Google' } },
  );
  if (!res.ok) throw new Error(`Metadata server returned ${res.status}`);
  // Google ID tokens last an hour; refresh well before that.
  serviceToken = { value: await res.text(), expiresAt: Date.now() + 45 * 60 * 1000 };
  return serviceToken.value;
}

/**
 * Settings the browser needs at runtime, so one build works in every environment.
 * Firebase's web config is public: it identifies the project, it does not grant access.
 */
app.get('/app-config.json', (_req, res) => {
  const projectId = process.env['FIREBASE_PROJECT_ID'] ?? '';
  res.set('Cache-Control', 'no-store');
  res.json({
    firebase: {
      apiKey: process.env['FIREBASE_API_KEY'] ?? '',
      authDomain: process.env['FIREBASE_AUTH_DOMAIN'] || `${projectId}.firebaseapp.com`,
      projectId,
    },
    // Local development only: point the browser at the Firebase Auth emulator, e.g. http://localhost:9099.
    authEmulator: process.env['FIREBASE_AUTH_EMULATOR_URL'] ?? '',
  });
});

/**
 * Forward /api to the backend on the same origin, so the browser needs no CORS and the
 * API address stays a server setting. The MCP endpoint and its OAuth login (used by apps such as
 * Claude) live in the API too and go the same way. The API learns the public address from
 * X-Forwarded-Host and -Proto, which it puts in the OAuth metadata.
 */
const forwardToApi: express.RequestHandler = async (req, res) => {
  try {
    const headers = new Headers();
    for (const name of [
      'authorization',
      'content-type',
      'accept',
      'accept-language',
      'mcp-protocol-version',
      'mcp-session-id',
      'last-event-id',
    ]) {
      const value = req.headers[name];
      if (typeof value === 'string') headers.set(name, value);
    }
    const proto = req.headers['x-forwarded-proto'];
    headers.set(
      'x-forwarded-proto',
      typeof proto === 'string' ? proto.split(',')[0] : req.protocol,
    );
    if (req.headers.host) headers.set('x-forwarded-host', req.headers.host);
    // The API limits OAuth requests per caller. Google's front end adds the address it saw last in
    // X-Forwarded-For, after anything the caller sent, so the last entry is the one to trust.
    const forwardedFor = req.headers['x-forwarded-for'];
    const clientIp =
      (typeof forwardedFor === 'string' ? forwardedFor.split(',').pop()?.trim() : undefined) ||
      req.socket.remoteAddress;
    if (clientIp) headers.set('x-firecalc-client-ip', clientIp);
    const token = await getServiceToken();
    if (token) headers.set('x-serverless-authorization', `Bearer ${token}`);
    const hasBody = !['GET', 'HEAD'].includes(req.method) && Buffer.isBuffer(req.body);
    const upstream = await fetch(apiUrl + req.originalUrl, {
      method: req.method,
      headers,
      body: hasBody ? new Uint8Array(req.body) : undefined,
    });
    res.status(upstream.status);
    for (const name of [
      'content-type',
      'location',
      'www-authenticate',
      'cache-control',
      'mcp-session-id',
    ]) {
      const value = upstream.headers.get(name);
      if (value) res.set(name, value);
    }
    res.send(Buffer.from(await upstream.arrayBuffer()));
  } catch {
    res.status(502).json({ title: 'The API is not reachable.', status: 502 });
  }
};
const rawBody = express.raw({ type: '*/*', limit: '1mb' });
// Broker exports can be bigger; the API allows 10 MB and checks the file itself.
const importBody = express.raw({ type: '*/*', limit: '10mb' });
const isImport = /^\/api\/(accounts\/[^/]+\/)?import\//;
app.use('/api', (req, res, next) =>
  isImport.test(req.originalUrl) ? importBody(req, res, next) : next(),
);
for (const path of [
  '/api',
  '/mcp',
  '/oauth',
  '/.well-known/oauth-protected-resource',
  '/.well-known/oauth-authorization-server',
])
  app.use(path, rawBody, forwardToApi);

/**
 * Serve static files from /browser
 */
app.use(
  express.static(browserDistFolder, {
    maxAge: '1y',
    index: false,
    redirect: false,
  }),
);

/**
 * Opening the app's pages starts waking the API straight away, while the browser still downloads the
 * scripts and loads Firebase, so its cold start and the database's wake-up are mostly over by the
 * time the first real request comes. At most once a minute; the answer is not waited for.
 */
let lastWake = 0;
app.use('/planner', (req, _res, next) => {
  if (req.method === 'GET' && Date.now() - lastWake > 60_000) {
    lastWake = Date.now();
    void getServiceToken()
      .then((token) =>
        fetch(apiUrl + '/api/warmup', {
          headers: token ? { 'x-serverless-authorization': `Bearer ${token}` } : {},
        }),
      )
      .catch(() => undefined);
  }
  next();
});

/**
 * Handle all other requests by rendering the Angular application.
 */
app.use((req, res, next) => {
  angularApp
    .handle(req)
    .then((response) => (response ? writeResponseToNodeResponse(response, res) : next()))
    .catch(next);
});

/**
 * Start the server if this module is the main entry point, or it is ran via PM2.
 * The server listens on the port defined by the `PORT` environment variable, or defaults to 4000.
 */
if (isMainModule(import.meta.url) || process.env['pm_id']) {
  const port = process.env['PORT'] || 4000;
  app.listen(port, (error) => {
    if (error) {
      throw error;
    }

    console.log(`Node Express server listening on http://localhost:${port}`);
  });
}

/**
 * Request handler used by the Angular CLI (for dev-server and during build) or Firebase Cloud Functions.
 */
export const reqHandler = createNodeRequestHandler(app);
