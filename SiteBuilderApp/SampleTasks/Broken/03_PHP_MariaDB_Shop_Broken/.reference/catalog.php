<!DOCTYPE html>
<html lang="ru" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
<head data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <meta charset="UTF-8" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <title data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Каталог — SiteBuilder Shop</title>
    <link rel="stylesheet" href="css/shop.css" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
</head>
<body data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
<header data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <strong data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">SiteBuilder Shop</strong>
    <a href="index.php" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Главная</a>
    <a href="catalog.php" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Каталог из БД</a>
</header>
<main data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <h1 data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Каталог товаров</h1>
    <?php
    require_once __DIR__ . '/includes/db.php';
    $db = sitebuilder_db();
    $sql = 'SELECT p.id, p.name, p.description, p.price, p.stock, c.title AS category_title
            FROM products p
            INNER JOIN categories c ON c.id = p.category_id
            WHERE p.is_active = 1
            ORDER BY p.id ASC';
    $result = $db->query($sql);
    if (!$result) {
        echo '<p class="error" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Ошибка запроса: ' . htmlspecialchars($db->error) . '</p>';
        $db->close();
        exit;
    }
    ?>
    <p class="summary" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Загружено из MariaDB (таблицы products, categories)</p>
    <table class="catalog-table" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
        <thead data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
        <tr data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
            <th data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">ID</th>
            <th data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Название</th>
            <th data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Категория</th>
            <th data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Описание</th>
            <th data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Цена</th>
            <th data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Остаток</th>
        </tr>
        </thead>
        <tbody data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
        <?php while ($row = $result->fetch_assoc()): ?>
            <tr data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
                <td><?= (int)$row['id'] ?></td>
                <td><?= htmlspecialchars($row['name']) ?></td>
                <td><span class="badge"><?= htmlspecialchars($row['category_title']) ?></span></td>
                <td><?= htmlspecialchars($row['description']) ?></td>
                <td><?= number_format((float)$row['price'], 2, '.', ' ') ?> ₽</td>
                <td><?= (int)$row['stock'] ?></td>
            </tr>
        <?php endwhile; ?>
        </tbody>
    </table>
    <?php
    $result->free();
    $db->close();
    ?>
</main>
</body>
</html>
