# Entry point of the public tunnel. It replaces the public host name with the local one in requests and the
# other way round in responses, so that an application with a fixed address works without any changes.
server {
    listen {{address}}:{{port}};
    access_log "{{logs}}/{{domain}}-share.log";

    # Only headers naming this very address are rewritten; foreign origins stay visible to the application.
    set $share_origin $http_origin;
    set $share_check "$host $http_origin";
    if ($share_check ~ "^(\S+) https://\1$") {
        set $share_origin "{{origin}}";
    }

    set $share_referer $http_referer;
    set $share_check "$host $http_referer";
    if ($share_check ~ "^(\S+) https://\1(/.*)$") {
        set $share_referer "{{origin}}$2";
    }

    set $share_connection "";
    if ($http_upgrade) {
        set $share_connection upgrade;
    }

    location / {
        proxy_pass {{scheme}}://{{address}}:{{site_port}};
        proxy_ssl_server_name on;
        proxy_ssl_name {{domain}};
        proxy_http_version 1.1;
        proxy_read_timeout 3600s;
        proxy_buffer_size 64k;
        proxy_buffers 16 32k;
        proxy_busy_buffers_size 128k;
        proxy_set_header Host {{authority}};
        proxy_set_header Origin $share_origin;
        proxy_set_header Referer $share_referer;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $share_connection;
        proxy_set_header Accept-Encoding "";

        proxy_redirect http://{{authority}} https://$host;
        proxy_redirect https://{{authority}} https://$host;
        proxy_cookie_domain {{domain}} $host;

        sub_filter_once off;
        sub_filter_types text/css text/xml text/javascript application/javascript application/json application/xml application/rss+xml application/manifest+json;
        sub_filter 'http://{{authority}}' 'https://$host';
        sub_filter '//{{authority}}' '//$host';
        sub_filter 'http:\/\/{{authority}}' 'https:\/\/$host';
        sub_filter '\/\/{{authority}}' '\/\/$host';
        sub_filter 'http%3A%2F%2F{{authority}}' 'https%3A%2F%2F$host';
        sub_filter '%2F%2F{{authority}}' '%2F%2F$host';
    }
}
