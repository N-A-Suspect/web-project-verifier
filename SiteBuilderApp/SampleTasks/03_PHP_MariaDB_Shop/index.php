<!DOCTYPE html>
<html lang="ru" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
<head data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <meta charset="UTF-8" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <title data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Магазин — главная</title>
    <link rel="stylesheet" href="css/shop.css" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
</head>
<body data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
<header data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <strong data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">SiteBuilder Shop</strong>
    <a href="index.php" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Главная</a>
    <a href="catalog.php" data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Каталог из БД</a>
</header>
<main data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">
    <h1 data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Интернет-магазин (тест PHP)</h1>
    <p data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>">Данные товаров хранятся в MariaDB. База: <code>sitebuilder_test</code>.</p>
    <p data-file="<?php echo __FILE__; ?>" data-line="<?php echo __LINE__; ?>"><a href="catalog.php">Открыть каталог товаров →</a></p>
    <?php
    require_once __DIR__ . '/includes/db.php';
    $db = sitebuilder_db();
    $count = 0;
    $res = $db->query('SELECT COUNT(*) AS c FROM products WHERE is_active = 1');
    if ($res && $row = $res->fetch_assoc()) {
        $count = (int)$row['c'];
    }
    $db->close();
    ?>
    <p class="summary">В базе сейчас активных товаров: <strong><?= $count ?></strong></p>
</main>
</body>
</html>
