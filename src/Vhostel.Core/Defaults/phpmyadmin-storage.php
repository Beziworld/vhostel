/**
 * Creates the database in which phpMyAdmin keeps bookmarks, history, relations and other extended features.
 * Any failure leaves phpMyAdmin working without them.
 */
(static function () use (&$cfg) {
    $id = (int) ($_REQUEST['server'] ?? 1);
    $server = $cfg['Servers'][$id] ?? $cfg['Servers'][1] ?? null;
    $script = defined('ROOT_PATH') ? ROOT_PATH . 'sql/create_tables.sql' : '';
    if ($server === null || ! is_file($script) || ! function_exists('mysqli_init')) {
        return;
    }

    $mode = (new mysqli_driver())->report_mode;
    mysqli_report(MYSQLI_REPORT_ERROR | MYSQLI_REPORT_STRICT);
    try {
        $link = mysqli_init();
        $link->options(MYSQLI_OPT_CONNECT_TIMEOUT, 2);
        $link->real_connect($server['host'], $server['user'], $server['password'], null, (int) $server['port']);
        // The table created last proves that the whole script has been executed.
        $ready = $link->query("SELECT 1 FROM information_schema.tables WHERE table_schema = 'phpmyadmin' AND table_name = 'pma__export_templates'")->num_rows > 0;
        if (! $ready) {
            $link->multi_query((string) file_get_contents($script));
            while ($link->more_results()) {
                $link->next_result();
            }
        }

        $link->close();
    } catch (Throwable $exception) {
        error_log('phpMyAdmin storage: ' . $exception->getMessage());
    } finally {
        mysqli_report($mode);
    }
})();
