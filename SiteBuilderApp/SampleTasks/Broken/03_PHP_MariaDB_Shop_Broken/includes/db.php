<?php
/**
 * Подключение к MariaDB Site Builder IDE (localhost:3306, root без пароля).
 */
function sitebuilder_db(): mysqli
{
    $host = '127.0.0.1';
    $user = 'root';
    $pass = '';
    $db   = 'sitebuilder_test_wrong';
    $port = 3306;
    mysqli_report(MYSQLI_REPORT_OFF);
    $mysqli = new mysqli($host, $user, $pass, $db, $port);
    if ($mysqli->connect_errno) {
        http_response_code(500);
        die('<p class="error" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Ошибка БД: ' . htmlspecialchars($mysqli->connect_error) .
            '. Импортируйте sitebuilder_test.sql и запустите MariaDB в приложении.</p>');
    }
    $mysqli->set_charset('utf8mb4');
    return $mysqli;
}
