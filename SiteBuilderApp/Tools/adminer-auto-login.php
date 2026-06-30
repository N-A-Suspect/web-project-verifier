<?php
function adminer_object() {
    class AdminerSoftware extends Adminer {
        function credentials() {
            // Автоматически подставляем данные для входа
            return array('localhost', 'root', '');
        }
        function login($login, $password) {
            // Разрешаем вход без пароля
            return true;
        }
    }
    return new AdminerSoftware;
}
// Подключаем оригинальный adminer
include "./adminer.php";
?>
