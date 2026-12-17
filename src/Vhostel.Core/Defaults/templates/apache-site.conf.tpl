<VirtualHost {{address}}:{{port}}>
    ServerName {{scheme}}://{{authority}}
{{aliases}}
    DocumentRoot "{{root}}"
    DirectoryIndex index.php index.html index.htm
    CustomLog "{{logs}}/{{domain}}-access.log" combined
    ErrorLog "{{logs}}/{{domain}}-error.log"
    ErrorDocument 403 "{{forbidden}}"
{{ssl}}
    <Directory "{{directory}}">
        Options FollowSymLinks
        AllowOverride All
        Require all granted
        CGIPassAuth On
    </Directory>
    <FilesMatch "\.php$">
        <If "-f %{REQUEST_FILENAME}">
            SetHandler "proxy:{{upstream}}/"
        </If>
    </FilesMatch>
{{user}}
</VirtualHost>
