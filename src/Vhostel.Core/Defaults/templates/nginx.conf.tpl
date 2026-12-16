worker_processes 1;
error_log "{{logs}}/nginx-error.log" warn;
pid "{{run}}/nginx.pid";

events {
    worker_connections 1024;
}

http {
    include "{{nginx_dir}}/conf/mime.types";
    default_type application/octet-stream;
    access_log off;
    server_tokens off;
    server_names_hash_bucket_size 128;
    keepalive_timeout 30;
    client_max_body_size 512m;
    fastcgi_read_timeout 3600s;
    fastcgi_buffers 16 32k;
    fastcgi_buffer_size 64k;
    fastcgi_busy_buffers_size 128k;

    gzip on;
    gzip_types text/css application/javascript application/json image/svg+xml;

{{user_http}}

    server {
        listen {{address}}:{{http_port}} default_server;
        listen {{address}}:{{https_port}} ssl default_server;
        server_name _;
        ssl_reject_handshake on;

        location / {
            return 404;
        }

        # Tells which configuration is in effect after a reload.
        location = /.vhostel {
            default_type text/plain;
            return 200 "{{generation}}";
        }
    }

{{sites}}
}
