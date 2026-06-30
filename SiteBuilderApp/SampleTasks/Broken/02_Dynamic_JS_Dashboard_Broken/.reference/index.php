<!DOCTYPE html>
<html lang="ru">
<head>
    <meta charset="UTF-8">
    <title>JS Дашборд</title>
    <link rel="stylesheet" href="css/dashboard.css">
</head>
<body>
<div class="wrap">
    <h1>Дашборд продаж (динамика JS)</h1>
    <p>Данные формируются в браузере. Используйте фильтры и кнопки ниже.</p>
    <div class="toolbar">
        <button type="button" class="btn active" id="filter-all">Все</button>
        <button type="button" class="btn secondary" id="filter-tech">Электроника</button>
        <button type="button" class="btn secondary" id="filter-books">Книги</button>
        <button type="button" class="btn" id="btn-inc">+1 к счётчику</button>
    </div>
    <div class="stats">
        <div class="stat-box">
            <div>Показано товаров</div>
            <strong id="stat-total">0</strong>
        </div>
        <div class="stat-box">
            <div>Счётчик кликов</div>
            <strong id="stat-clicks">0</strong>
        </div>
    </div>
    <table id="product-table">
        <thead>
        <tr>
            <th>ID</th>
            <th>Название</th>
            <th>Категория</th>
            <th>Цена</th>
        </tr>
        </thead>
        <tbody></tbody>
    </table>
    <div id="detail-panel">
        <strong>Детали:</strong>
        <span id="detail-text">Выберите строку в таблице</span>
    </div>
</div>
<script src="js/dashboard.js"></script>
</body>
</html>
