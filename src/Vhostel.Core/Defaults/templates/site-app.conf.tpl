{{redirect}}
server {
{{listen}}
    server_name {{names}};
    access_log "{{logs}}/{{domain}}-access.log";
    error_log "{{logs}}/{{domain}}-error.log" warn;

    proxy_http_version 1.1;
    proxy_read_timeout 3600s;
    proxy_buffer_size 64k;
    proxy_buffers 16 32k;
    proxy_busy_buffers_size 128k;
    proxy_set_header Host $http_host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    # Required by WebSocket connections, which refresh the page during development.
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection $http_connection;

{{user}}

    location / {
        proxy_pass http://{{address}}:{{port}};
        error_page 502 504 @starting;
    }

    location @starting {
        default_type text/html;
        charset utf-8;
        return 502 "{{message}}";
    }
}
