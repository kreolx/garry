export interface HouseSpellInfo {
  id: string;
  name: string;
}

export interface HouseInfo {
  id: string;
  name: string;
  color: string;
  robeColor: string;
  hatColor: string;
  attack: HouseSpellInfo;
  protection: HouseSpellInfo;
  healing: HouseSpellInfo;
}

export const HOUSES: readonly HouseInfo[] = [
  {
    id: 'gryffindor',
    name: 'Гриффиндор',
    color: '#a83548',
    robeColor: 'festive_burgundy',
    hatColor: 'burgundy',
    attack: { id: 'stupefy', name: 'Ступефай' },
    protection: { id: 'protego_maxima', name: 'Протего Максима' },
    healing: { id: 'episkey', name: 'Эпискей' },
  },
  {
    id: 'slytherin',
    name: 'Слизерин',
    color: '#357a5e',
    robeColor: 'emerald',
    hatColor: 'forest',
    attack: { id: 'sectumsempra', name: 'Сектумсемпра' },
    protection: { id: 'serpens_ward', name: 'Змеиный заслон' },
    healing: { id: 'vulnera_sanentur', name: 'Вульнера Санентур' },
  },
  {
    id: 'pufenduy',
    name: 'Пуфендуй',
    color: '#d4a017',
    robeColor: 'midnight_snow',
    hatColor: 'snow',
    attack: { id: 'expulso', name: 'Экспульсо' },
    protection: { id: 'pufenduy_guard', name: 'Щит верного барсука' },
    healing: { id: 'ferula', name: 'Ферула' },
  },
  {
    id: 'hufflpaf',
    name: 'Хафлпаф',
    color: '#5b709c',
    robeColor: 'navy',
    hatColor: 'midnight',
    attack: { id: 'expelliarmus', name: 'Экспеллиармус' },
    protection: { id: 'hufflpaf_ward', name: 'Воздушный купол' },
    healing: { id: 'brackium_emendo', name: 'Бракиум Эмендо' },
  },
] as const;
