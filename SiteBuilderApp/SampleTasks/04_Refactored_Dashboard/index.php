<!DOCTYPE html>
<html lang="ru">
<head>
    <meta charset="UTF-8">
    <title>Панель управления (JS)</title>
    <link rel="stylesheet" href="css/theme.css">
</head>
<body class="bg-gray">
    <main id="app-root">
        <header>
            <h1 class="title">Контрольная панель: Продажи</h1>
            <p class="subtitle">Интерактивный интерфейс данных. Работа с событиями и фильтрацией.</p>
        </header>

        <section class="controls-area">
            <nav id="nav-filters">
                <button data-type="all" class="nav-link active">Показать всё</button>
                <button data-type="tech" class="nav-link">Техника</button>
                <button data-type="books" class="nav-link">Литература</button>
            </nav>
            <div class="action-bar">
                <button id="increment-btn" class="main-btn">Увеличить показатель</button>
            </div>
        </section>

        <div class="metrics-grid">
            <article class="metric-card">
                <span class="label">Видно записей:</span>
                <span id="label-count" class="value">0</span>
            </article>
            <article class="metric-card">
                <span class="label">Всего нажатий:</span>
                <span id="label-clicks" class="value">0</span>
            </article>
        </div>

        <section class="table-container">
            <table class="data-grid">
                <thead>
                    <tr>
                        <th>#</th>
                        <th>Наименование</th>
                        <th>Тип</th>
                        <th>Стоимость</th>
                    </tr>
                </thead>
                <tbody id="grid-body">
                    <!-- Заполняется JS -->
                </tbody>
            </table>
        </section>

        <footer class="info-footer">
            <div id="selection-box">
                <i class="hint">Выберите элемент из списка...</i>
            </div>
        </footer>
    </main>

    <script src="js/main.js"></script>
</body>
</html>
