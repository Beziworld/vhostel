{{redirect}}
server {
{{listen}}
    server_name {{names}};
    access_log off;
    error_log "{{logs}}/{{domain}}-error.log" warn;

    set $apache http://{{address}}:{{http_port}};
    if ($scheme = https) {
        set $apache https://{{address}}:{{https_port}};
    }

    proxy_ssl_server_name on;
    proxy_ssl_name {{domain}};
    proxy_http_version 1.1;
    proxy_read_timeout 3600s;
    proxy_buffer_size 64k;
    proxy_buffers 16 32k;
    proxy_busy_buffers_size 128k;
    proxy_redirect off;
    proxy_set_header Host $http_host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header Connection "";

    # Placed first so that hidden files take precedence over every other location.
    location ~ /\.(?!well-known/) {
        return 404;
    }

{{user}}

{{static}}

    location / {
        proxy_pass $apache;
    }
}
