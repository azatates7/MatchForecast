FROM node:22-alpine AS build
WORKDIR /src
COPY package*.json ./
RUN npm ci --ignore-scripts
COPY . .
# Hangi API sürümü: v1'e dönmek için imaj --build-arg VITE_API_BASE=/api ile derlenir.
ARG VITE_API_BASE=/api/v2
ENV VITE_API_BASE=$VITE_API_BASE
RUN npm run build

FROM nginx:alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY security-headers.conf /etc/nginx/security-headers.conf
COPY share-api.conf /etc/nginx/share-api.conf
COPY jobs-api.conf.template /etc/nginx/templates/jobs-api.conf.template
ENV JOBS_PANEL_API=v1
COPY --from=build /src/dist /usr/share/nginx/html