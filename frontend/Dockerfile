# Build stage (Node 20)
FROM node:20-alpine AS build
WORKDIR /app

COPY package.json ./
RUN npm install

COPY . .
ARG VITE_API_URL=/api
ENV VITE_API_URL=$VITE_API_URL
RUN npm run build

# Runtime stage (Nginx com suporte a template envsubst para Docker Compose e Railway)
FROM nginx:1.27-alpine
ENV API_GATEWAY_URL=http://api-gateway:8080
ENV NGINX_ENVSUBST_FILTER=API_GATEWAY_URL
COPY nginx.conf /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
