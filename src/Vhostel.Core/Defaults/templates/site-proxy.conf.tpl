{{redirect}}
server {
{{listen}}
    server_name {{names}};
    access_log "{{logs}}/{{domain}}-access.log";
    error_log "{{logs}}/{{domain}}-error.log" warn;

    proxy_http_version 1.1;
    proxy_connect_timeout 10s;
    proxy_read_timeout 3600s;
    proxy_buffer_size 64k;
    proxy_buffers 16 32k;
    proxy_busy_buffers_size 128k;
    proxy_ssl_server_name on;
    proxy_set_header Host {{host}};
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Host $http_host;
    proxy_set_header X-Forwarded-Proto $scheme;
    # Required by WebSocket connections.
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $http_connection;

{{user}}

    location / {
        proxy_pass {{target}};
        error_page 502 504 @unavailable;
    }

    location @unavailable {
        default_type text/html;
        charset utf-8;
        return 502 "{{message}}";
    }
}
