FROM node:22-alpine
WORKDIR /gateway
COPY gateway.mjs ./gateway.mjs
USER node
ENV RG_LOCAL_STORAGE_CORS=1 BIND_HOST=0.0.0.0 PORT=9000
CMD ["node", "gateway.mjs"]
