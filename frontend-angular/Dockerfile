FROM node:22-alpine AS build
WORKDIR /src
COPY package*.json ./
RUN npm ci --ignore-scripts
COPY . .
RUN npm run build

FROM nginx:alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY security-headers.conf /etc/nginx/security-headers.conf
COPY share-api.conf /etc/nginx/share-api.conf
COPY jobs-api.conf.template /etc/nginx/templates/jobs-api.conf.template
ENV JOBS_PANEL_API=v1
COPY --from=build /src/dist/frontend-angular/browser /usr/share/nginx/html