# The website: Next.js built once, served by the standalone Node server. API_BASE_URL and
# PUBLIC_API_URL are read at run time, so one image works in every environment.
FROM node:22-alpine AS deps
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci

FROM node:22-alpine AS build
WORKDIR /app
ENV NEXT_TELEMETRY_DISABLED=1
COPY --from=deps /app/node_modules ./node_modules
COPY . .
RUN npm run build

FROM node:22-alpine
WORKDIR /app
ENV NODE_ENV=production NEXT_TELEMETRY_DISABLED=1 PORT=3000 HOSTNAME=0.0.0.0
RUN addgroup -S eisenberg && adduser -S eisenberg -G eisenberg
COPY --from=build --chown=eisenberg:eisenberg /app/.next/standalone ./
COPY --from=build --chown=eisenberg:eisenberg /app/.next/static ./.next/static
USER eisenberg
EXPOSE 3000
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s CMD wget -qO- http://127.0.0.1:3000/healthz || exit 1
CMD ["node", "server.js"]
