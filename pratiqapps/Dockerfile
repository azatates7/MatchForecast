# pratiqapps.com tanıtım sitesi: derleme adımı yok, statik dosyalar nginx ile sunulur.
FROM nginx:alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY index.html style.css app-ads.txt /usr/share/nginx/html/
COPY icons /usr/share/nginx/html/icons
COPY en /usr/share/nginx/html/en
COPY kurye-is-basinda /usr/share/nginx/html/kurye-is-basinda
