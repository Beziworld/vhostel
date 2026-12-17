{{redirect}}
server {
{{listen}}
    server_name {{names}};
    root "{{root}}";
    index index.php index.html index.htm;
    access_log "{{logs}}/{{domain}}-access.log";
    error_log "{{logs}}/{{domain}}-error.log" warn;

    # Placed first so that hidden files take precedence over every other location.
    location ~ /\.(?!well-known/) {
        return 404;
    }

{{profile}}
{{user}}

    # Answers of the application itself are not replaced.
    error_page 403 @forbidden;
    location @forbidden {
        default_type text/html;
        charset utf-8;
        return 403 "{{forbidden}}";
    }

    location / {
        try_files $uri $uri/ {{fallback}};
    }

    location ~ [^/]\.php(/|$) {
        fastcgi_split_path_info ^(.+?\.php)(/.*)$;
        # try_files resets the captured path info, hence the copy.
        set $path_info $fastcgi_path_info;
        try_files $fastcgi_script_name =404;
        include "{{nginx_dir}}/conf/fastcgi_params";
        fastcgi_param SCRIPT_FILENAME $document_root$fastcgi_script_name;
        fastcgi_param PATH_INFO $path_info;
        fastcgi_pass {{upstream}};
    }
}
