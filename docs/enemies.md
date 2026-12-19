# Враги леса и руин замка

Документ содержит концепции противников, их базовые характеристики, способности и уязвимости. Численные значения являются отправной точкой для последующей игровой балансировки.

## Лес

### Шипастый волк

**Статус:** спрайты, четыре направления движения, боевое поведение и получение урона реализованы; автоматическое появление волков на карте включено. Используются анимации idle, ходьбы, атаки и смерти из `client/public/enemies/thorn-wolf`. Подробная интеграция описана в `docs/client.md`.

- **Вид и роль:** зверь, стремительный боец ближнего боя.
- **Здоровье:** 220.
- **Урон:** 18.
- **Скорость:** высокая.
- **Способности:** прыгает на дальнюю цель, сбивая произнесение заклинаний; воем подзывает двух волков с меньшим здоровьем.
- **Уязвимость:** после неудачного прыжка на 3 секунды получает повышенный урон.

### Каменноспинный кабан

- **Вид и роль:** зверь, тяжёлый штурмовик.
- **Здоровье:** 450.
- **Урон:** 32.
- **Скорость:** средняя, во время разбега очень высокая.
- **Способности:** лобовая броня снижает урон на 60%; таранит игроков и оглушает их при столкновении со стеной или деревом; при здоровье ниже 30% впадает в ярость, но перестаёт защищать спину.

### Паук-тенетник

- **Вид и роль:** паукообразное, контролирующий противник.
- **Здоровье:** 280.
- **Урон:** 14 и дополнительный урон ядом.
- **Скорость:** высокая.
- **Способности:** замедляет жертву паутиной, отступает при сближении и откладывает яйца, из которых появляются маленькие пауки; яд складывается до трёх раз.
- **Уязвимость:** огненные заклинания мгновенно сжигают паутину и яйца.

### Рой лесных пикси

- **Вид и роль:** магические существа, мобильный враг с контролем.
- **Здоровье:** 300 на весь рой.
- **Урон:** 8 за атаку.
- **Скорость:** очень высокая.
- **Способности:** состоит из пяти пикси с общим запасом здоровья; подбрасывает игрока в воздух, сбивает заклинания и утаскивает выпавшие предметы; после потери половины здоровья разделяется на две группы.
- **Уязвимость:** атаки по площади.

### Болотный огонёк

- **Вид и роль:** дух, дальнобойный маг.
- **Здоровье:** 180.
- **Урон:** 24.
- **Скорость:** средняя, игнорирует препятствия.
- **Способности:** создаёт две ложные копии, телепортируется на короткие расстояния и похищает ману.
- **Уязвимость:** перед телепортацией на секунду становится видимым и уязвимым для контроля.

### Грибной знахарь

- **Вид и роль:** растительное существо, поддержка.
- **Здоровье:** 360.
- **Урон:** 12.
- **Скорость:** низкая.
- **Способности:** лечит находящихся рядом существ, выпускает замедляющие споры и выращивает взрывающиеся грибы; после смерти оставляет ядовитое облако.
- **Уязвимость:** прерывание лечения оглушает его на 4 секунды.

### Древень-корнехват

- **Вид и роль:** древесное существо, защитник территории.
- **Здоровье:** 700.
- **Урон:** 36.
- **Скорость:** низкая.
- **Способности:** обездвиживает игрока корнями, закрывается непробиваемой корой и восстанавливает здоровье возле деревьев; во время восстановления не может двигаться.
- **Уязвимость:** огонь наносит повышенный урон и останавливает регенерацию.

### Лесной тролль-валуномет

- **Вид и роль:** великан, редкий сильный противник.
- **Здоровье:** 1 100.
- **Урон:** 48.
- **Скорость:** низкая.
- **Способности:** бросает валуны по дуге, наносит удары дубиной по площади и рыком отбрасывает окружающих врагов; при здоровье ниже 20% начинает атаковать быстрее, но перестаёт использовать дальние атаки.
- **Уязвимость:** после броска камня должен достать новый, становясь уязвимым.

## Руины замка

### Оживлённые рыцарские доспехи

- **Вид и роль:** конструкт, тяжёлый защитник.
- **Здоровье:** 750.
- **Урон:** 38.
- **Скорость:** низкая.
- **Способности:** щит блокирует атаки спереди; круговой удар мечом поражает всех рядом; может бросить щит как снаряд.
- **Уязвимость:** магические атаки в спину повреждают скрепляющее доспехи заклинание и временно обездвиживают их.

### Призрак разрушенной башни

- **Вид и роль:** нежить, мобильный маг.
- **Здоровье:** 300.
- **Урон:** 26.
- **Скорость:** средняя.
- **Способности:** проходит сквозь стены, на короткое время становится бесплотным и накладывает страх, заставляющий игрока отступать.
- **Уязвимость:** материален во время атаки; светящиеся и огненные заклинания лишают его способности становиться бесплотным.

### Крылатая гаргулья

- **Вид и роль:** каменное существо, воздушный штурмовик.
- **Здоровье:** 520.
- **Урон:** 34.
- **Скорость:** высокая в полёте.
- **Способности:** пикирует на игрока, поднимается на недоступную для ближнего боя высоту и сбрасывает обломки кладки; на земле получает на 30% меньше физического урона.
- **Уязвимость:** после столкновения со стеной её каменная защита рассыпается.

### Рой проклятых крыс

- **Вид и роль:** зачарованные грызуны, враг с постепенным уроном.
- **Здоровье:** 240.
- **Урон:** 6 за укус.
- **Скорость:** очень высокая.
- **Способности:** окружает цель, накладывает кровотечение и прогрызает созданные заклинаниями преграды; при получении урона по площади распадается на маленькие группы и разбегается, а затем снова собирается вокруг цели.

### Костяной чародей

- **Вид и роль:** нежить, дальнобойный заклинатель.
- **Здоровье:** 380.
- **Урон:** 30.
- **Скорость:** низкая.
- **Способности:** стреляет костяными осколками, возводит костяные стены и воскрешает одного поверженного скелета; один раз восстанавливается после смерти с 30% здоровья, если не разрушить оставшийся магический череп.

### Портрет-дозорный

- **Вид и роль:** зачарованный предмет, стационарная поддержка.
- **Здоровье:** 260.
- **Урон:** 18.
- **Скорость:** не перемещается по земле.
- **Способности:** замечает игрока через укрытия, вызывает доспехи и отмечает цель, увеличивая входящий по ней урон; перемещается между соседними рамами.
- **Уязвимость:** разрыв холста наносит большой урон, а заклинание невидимости позволяет пройти незамеченным.

### Мародёр с арбалетом

- **Вид и роль:** человек, дальнобойный боец и минёр.
- **Здоровье:** 420.
- **Урон:** 36.
- **Скорость:** средняя.
- **Способности:** устанавливает растяжки, стреляет из укрытий и использует дымовую бомбу для отступления; перезарядка занимает 4 секунды.
- **Уязвимость:** при сближении переключается на короткий клинок, но теряет часть защиты.

### Пожиратель эха

- **Вид и роль:** теневое существо, редкий магический противник.
- **Здоровье:** 620.
- **Урон:** зависит от скопированного заклинания.
- **Скорость:** высокая.
- **Способности:** копирует последнее применённое против него заклинание, перемещается между тенями и временно блокирует один случайный навык игрока.
- **Уязвимость:** яркий свет заставляет его покинуть тень и запрещает копирование на 6 секунд.

## Групповые боссы

Боссы рассчитаны на группу из 3–5 игроков. Здоровье указано для троих; за четвёртого и пятого игрока оно увеличивается на 30% за каждого. Механики фаз делают победу в одиночку невозможной.

### Сердце Проклятого Бора

- **Вид:** исполинское растительное существо.
- **Биом:** лес.
- **Здоровье:** 12 000.
- **Урон:** 55.
- **Способности:** атакует корнями, ядовитыми семенами и падающими стволами.
- **Групповая механика:** на фазах сердца открывает три корневые печати в разных частях арены. Их должны одновременно активировать три игрока, иначе босс остаётся неуязвимым. После активации сердце открывается на 15 секунд. Один игрок удерживает внимание босса, пока остальные взаимодействуют с печатями и освобождают попавших в корни союзников.

### Мать Паутинной Чащи

- **Вид:** гигантская паучиха.
- **Биом:** лес.
- **Здоровье:** 10 500.
- **Урон:** 42 и дополнительный урон сильным ядом.
- **Способности:** перемещается по потолку, разделяет арену паутиной, отравляет землю и вызывает паучат; периодически заключает цель в неразрывный кокон, который может разрезать только другой игрок.
- **Групповая механика:** на последней фазе одновременно открываются три паутинные железы, которые нужно уничтожить за 10 секунд. Ядовитый статус передаётся при близком контакте, поэтому группе необходимо распределять позиции и своевременно очищать друг друга.

### Несгибаемый Кастелян

- **Вид:** древний рыцарский конструкт.
- **Биом:** руины замка.
- **Здоровье:** 15 000.
- **Урон:** 65.
- **Способности:** сражается мечом, щитом и цепями, притягивающими дальнобойных игроков.
- **Групповая механика:** вызывает одного бойца на поединок. Внутри магического круга союзники не могут помочь ему напрямую. Остальные игроки должны разрушать питающие доспехи колонны и защищаться от оживших клинков. Пока хотя бы одна колонна цела, Кастелян восстанавливает здоровье. После разрушения всех колонн щит раскалывается, и группа получает короткое окно для атаки.

### Король Пустых Залов

- **Вид:** призрачный владыка замка.
- **Биом:** руины замка.
- **Здоровье:** 14 000.
- **Урон:** 50.
- **Способности:** накладывает страх, меняет игроков местами и затягивает их в призрачные версии залов.
- **Групповая механика:** на 70% и 35% здоровья разделяется на три души в отдельных комнатах. Души необходимо удерживать на низком здоровье одновременно, иначе уничтоженная душа возрождается. Игроки в разных комнатах могут открывать друг другу проходы и снимать проклятия. После объединения душ Король появляется с разрушенной защитой.

### Трёхглавый Страж Разрушенной Цитадели

- **Вид:** химера из льва, виверны и демонического козла.
- **Биом:** граница леса и замковых руин.
- **Здоровье:** 18 000.
- **Урон:** 60–85 в зависимости от головы.
- **Способности:** лев сражается вблизи, виверна атакует ядом с воздуха, а козёл произносит разрушительные заклинания. Каждая голова имеет собственную шкалу ярости и требует отдельного сдерживающего игрока.
- **Групповая механика:** главная атака босса — три перекрёстных луча. Три игрока должны одновременно отразить их обратно в соответствующие головы. Без этого босс восстанавливает здоровье и усиливается. На последней фазе головы отделяются, и группе нужно убить их с интервалом не более 12 секунд, иначе погибшие головы отрастают заново.

## PixelLab: промпты для генерации спрайтов

Промпты написаны на английском для стабильной генерации. Волк является эталоном качества: намеренно простой и грубый пиксель-арт, крупные цветовые пятна, мало мелких деталей, одинаковые габариты и точка опоры во всех проекциях.

### Общие параметры и требования

- Метод: `create-character-v3`; для волка — шаблон `dog`, для остальных существ — ближайший по анатомии шаблон.
- Анимации: `skeleton-v3`, отдельные наборы `idle`, `walk`, `attack`, `death`.
- Направления: `left`, `right`, `up`, `down`; каждую проекцию генерировать отдельно, зеркалирование не использовать.
- Для каждого действия и направления: 8 кадров, холст 96×96, прозрачный фон.
- Обычное существо занимает примерно 60–72 px по наибольшей стороне, босс — 76–86 px. Масштаб, центр и точка опоры не меняются между кадрами и направлениями.
- Эталон стиля для всех существ после волка: `assets/enemy/pixellab-wolf-v2/left/idle-00.png`. Референс задаёт плотность деталей, палитру, толщину контуров и общий уровень упрощения, а не анатомию нового существа.
- После генерации кадры центрировать на едином холсте без индивидуального масштабирования персонажа. Смерть заканчивается лежащим телом, рассыпавшимся конструктом или исчезнувшим духом и удерживается на последнем кадре.

**Общий блок качества — добавлять в конец каждого персонального промпта:**

```text
Render as deliberately simple retro pixel art with a chunky readable silhouette, a limited palette of 12–16 colors, large flat color clusters, dark pixel outlines and no antialiasing. Keep detail sparse and slightly rough, matching the supplied thorn wolf style reference; do not make a polished illustration. Use one consistent character size, baseline, center and proportions in every view and frame. Exactly one game character per frame: no duplicate copies, no grid, no contact sheet and no sprite-sheet layout; a swarm is one cohesive formation only. Four-footed creatures must always stand, walk, attack and die on four paws; never rear up onto two legs. Make idle, walk, attack and death clearly distinguishable through strong poses and restrained motion. Transparent background, full character visible, no ground, no scenery, no cast shadow, no text, no UI, no border. No photorealism, smooth gradients, vector shapes, fur strands, tiny ornamentation, extra limbs, changing accessories, camera rotation, perspective changes, cropping or frame-to-frame scale changes.
```

Ниже дан персональный блок для каждого существа. Полный запрос к PixelLab состоит из персонального блока и общего блока качества; направления и действия передаются параметрами, перечисленными выше.

Для пакетной генерации используется `scripts/generate-enemies-pixellab.py`. Скрипт читает промпты из этого документа, создаёт персонажа через `create-character-v3`, запускает `skeleton-v3` для четырёх кардинальных направлений, скачивает исходные кадры в `assets/enemy/pixellab-<slug>` и собирает игровые листы в `client/public/enemies/<slug>`. Токен передаётся только через переменную окружения `PIXELLAB_API_KEY`; состояние заданий сохраняется в `pixellab-jobs.json`, поэтому прерванную команду можно повторить без повторного создания уже поставленных анимаций.

```bash
PIXELLAB_API_KEY=<token> uv run --with pillow --no-project python scripts/generate-enemies-pixellab.py stoneback-boar webweaver-spider
```

### Шипастый волк

Эталонный персональный блок, к которому применяются те же требования качества:

```text
Create a thorn wolf, a fast magical forest beast and melee fighter. Give it a low long body, coarse dark gray-green fur suggested by only a few pixel clusters, a short bristling mane of large thorn-like spikes, amber eyes, a blunt muzzle and a medium tail. Keep the silhouette lean and aggressive rather than cute. The attack is a short forward lunge and bite; death ends with the wolf lying on its side. All four views show the same quadruped with identical body length, spike count and colors.
```

### Каменноспинный кабан

```text
Using the supplied thorn wolf as the mandatory style reference, create a stone-backed boar, a heavy forest charger. Use a squat broad quadruped body, a large boar head, two short tusks and three massive slate-gray stone plates along the spine. Dark brown hide should appear only in broad flat patches; avoid fur detail. Show its armored forehead clearly in the front view. Attack is a head-down tusk ram, walk is heavy and deliberate, and death ends with the boar collapsed on its belly with legs tucked beneath it.
```

### Паук-тенетник

```text
Using the supplied thorn wolf as the mandatory style reference, create a webweaver spider with exactly eight long jointed legs, a low wide cephalothorax and a large oval abdomen. Use charcoal-purple pixels, two dull green markings and tiny pale fangs, keeping the anatomy easy to read at small size. Attack is a quick forward mandible strike with one pixel strand of web; death folds all eight legs inward around the body. Keep leg thickness and abdomen size consistent in all four views.
```

### Рой лесных пикси

```text
Using the supplied thorn wolf as the mandatory style reference, create one cohesive swarm of exactly five tiny forest pixies treated as a single game character. Each pixie has a simple leaf-green body, a round pale face and two large translucent wings made from flat pixel clusters. Arrange them in a tight readable diamond formation with small gaps, not one merged silhouette. Attack makes the swarm dart forward together; death scatters five fading leaf shapes. Preserve the same five figures and formation scale in every view.
```

### Болотный огонёк

```text
Using the supplied thorn wolf as the mandatory style reference, create a marsh wisp, a small floating spirit mage. Its body is one compact pale cyan flame around a dark hollow face, with two short trailing flame ribbons below and no legs. Use only cyan, muted teal and a few pale pixels; keep the glow blocky and restrained. Idle gently pulses, movement drifts, attack shoots a single small flame forward, and death breaks the flame into a few dim pixels. The front, back and side silhouettes must retain equal visual weight.
```

### Грибной знахарь

```text
Using the supplied thorn wolf as the mandatory style reference, create a squat mushroom herbalist creature. Give it a broad ochre cap with three large cream spots, a short moss-green body, two stubby arms and two root-like feet. Add one simple wooden staff with a single mushroom at its tip and no small accessories. Attack releases two blocky spore clouds from the cap; death droops the cap over a collapsed body. Keep the cap circular and equally large in all views and never add extra limbs.
```

### Древень-корнехват

```text
Using the supplied thorn wolf as the mandatory style reference, create a compact treant root-grabber with a thick bark trunk, two branch arms, two wide root feet and a heavy crown of only five leaf clusters. Carve one angular brow and two amber eye pixels into the trunk. Use rough brown and muted green blocks without wood-grain detail. Attack sends two blunt roots forward from the feet; death splits the trunk into a few large pieces. Preserve the same crown width and rooted stance in all four directions.
```

### Лесной тролль-валуномет

```text
Using the supplied thorn wolf as the mandatory style reference, create a stocky forest troll boulder-thrower. Give it moss-gray skin, a heavy jaw, long arms, a simple dark loincloth and one oversized rounded boulder held in one hand. Use a massive silhouette with very few facial pixels and no detailed muscles or jewelry. Attack is an overhead boulder throw with both feet planted; death drops the boulder beside the fallen troll. Keep equipment, proportions and ground contact identical across views and frames.
```

### Оживлённые рыцарские доспехи

```text
Using the supplied thorn wolf as the mandatory style reference, create an empty animated suit of knight armor, a heavy shield guardian. Use bulky dark steel plates, a closed helmet with a narrow cyan glow, one broad kite shield and one plain arming sword. There is no person or skin inside the armor. Attack is a wide sword sweep followed by a shield recoil; death separates the armor into a helmet, breastplate and several large plate pieces. Keep metal shading flat and sparse, with identical equipment in every view.
```

### Призрак разрушенной башни

```text
Using the supplied thorn wolf as the mandatory style reference, create a ghost of a ruined tower, a floating medieval spirit in a tattered hooded robe. Use a desaturated blue-gray silhouette, a dark empty hood, two pale eye pixels and a torn tapering lower body instead of legs. Add one broken stone chain link motif on the chest, without ornate fabric detail. Attack reaches forward with both spectral hands; death dissolves the robe from bottom to top into a few square wisps. Keep the hood and body size stable in all directions.
```

### Крылатая гаргулья

```text
Using the supplied thorn wolf as the mandatory style reference, create a stone gargoyle with a crouched four-limbed body, two large bat wings, small horns and a short tail. Use cold gray clusters and three darker crack marks, avoiding intricate masonry texture. Its claws remain on the ground during idle and movement; only the attack shows a short forward pounce with wings spread. Death folds the wings and breaks off one horn beside the collapsed body. Keep both wings and all four limbs visible and consistent in every projection.
```

### Рой проклятых крыс

```text
Using the supplied thorn wolf as the mandatory style reference, create a single swarm character made of exactly seven cursed rats. Each rat is a simple dark brown quadruped with a pale curved tail, one violet eye pixel and no fur detail. Arrange them as a tight crawling wedge with distinct silhouettes and no overlapping pile. Attack makes the front rats lunge and bite; death leaves a few scattered tail and dust pixels. All rats remain on four paws, and every frame retains the same count, scale and overall footprint.
```

### Костяной чародей

```text
Using the supplied thorn wolf as the mandatory style reference, create a skeletal warlock in a ragged dark plum robe. Give it a large readable skull, simple ivory bone hands, a black staff topped by one small glowing green skull and no exposed intricate rib detail. Attack raises the staff and releases one angular green bolt; death drops the staff and leaves a separate skull beside a collapsed robe. Preserve the skull size, robe length and staff position across all four views.
```

### Портрет-дозорный

```text
Using the supplied thorn wolf as the mandatory style reference, create an enchanted rectangular portrait sentinel inside a chunky tarnished brass frame. The painting shows a stern armored watchman from the waist up against a flat dark burgundy background, with two unnatural pale eyes and one small painted sword. For side views show a shallow framed object with the painted figure flattened but recognizable, not a free-standing human. Attack flashes the eyes and thrusts the painted sword outward; death tears the canvas into three large ragged sections while leaving the frame visible.
```

### Мародёр с арбалетом

```text
Using the supplied thorn wolf as the mandatory style reference, create a human marauder crossbowman in a patched brown cloak and simple iron shoulder plates. Give him a low hood, a compact crossbow, one short belt knife and no tiny straps or decorative equipment. Attack clearly raises and fires the crossbow with a brief pale bolt; death drops the crossbow beside the fallen cloaked body. Keep the same hood, weapon length and body proportions in front, back and both side views.
```

### Пожиратель эха

```text
Using the supplied thorn wolf as the mandatory style reference, create an echo devourer, a lean shadow creature with a featureless oval head, two long arms, two digitigrade legs and a floating ring of three violet rune pixels behind its shoulders. Its body is nearly black with only a few dark violet edge clusters and no realistic anatomy detail. Attack opens a bright violet vertical mouth in its torso and emits one square sound wave; death collapses the shadow into a flat puddle as the runes vanish. Keep rune count and silhouette consistent.
```

### Сердце Проклятого Бора

```text
Using the supplied thorn wolf as the mandatory style reference, create a colossal cursed forest heart boss: a massive gnarled stump with a glowing crimson heart exposed in a vertical chest cavity, three large root seals around its base, two branch arms and thick spreading roots instead of legs. Use broad dark bark and muted moss clusters, with the heart as the only saturated color. Attack slams roots and branch arms downward; death extinguishes the heart and splits the stump into several large chunks. Keep all three seals and the heart visible in every suitable view.
```

### Мать Паутинной Чащи

```text
Using the supplied thorn wolf as the mandatory style reference, create a giant broodmother spider boss with exactly eight thick segmented legs, a wide armored cephalothorax and an enormous abdomen marked by three large pale web glands. Use charcoal and desaturated violet clusters with small toxic green fangs, avoiding dense hair or ornate patterns. Attack strikes with the front legs and releases a broad web fan; death curls the legs beneath the cracked abdomen. Keep all three glands, leg thickness and body proportions consistent across directions.
```

### Несгибаемый Кастелян

```text
Using the supplied thorn wolf as the mandatory style reference, create an ancient castellan construct boss: towering empty plate armor with a cracked square greathelm, a massive chipped tower shield, a broad sword and two heavy animated chains. Use dull steel and faded gold in large clusters, with a cyan magical core visible through one breastplate crack. Attack combines a shield slam and horizontal sword sweep; death scatters the large armor pieces around the dim core. Maintain identical shield, chains and proportions in every view.
```

### Король Пустых Залов

```text
Using the supplied thorn wolf as the mandatory style reference, create a ghostly king of empty halls, a tall spectral ruler in a torn floor-length royal robe with a broken crown and a simple scepter. Use desaturated indigo, bone white and a few faded gold pixels; the face is a dark void with two cold eyes and no detailed portrait. Attack raises the scepter and releases three large angular soul shards; death drops the crown as the robe dissolves upward into square wisps. Keep crown shape and body scale fixed across views.
```

### Трёхглавый Страж Разрушенной Цитадели

```text
Using the supplied thorn wolf as the mandatory style reference, create a huge three-headed citadel chimera boss with one shared quadruped lion-like body. Place a lion head at center, a wyvern head on a long neck to its left and a demonic goat head to its right, plus one broad pair of bat wings and a heavy tail. Use tawny brown, dark teal and muted crimson in large clusters, with no fine scales or fur. Attack gives each head a short synchronized strike; death collapses all four legs and lays the three necks on the ground. Never add heads, remove legs or rear the body upright, and keep every head readable in all four projections.
```
