# Что умеет агент в ModPlus и BIM‑STARTER

Каталоги описывают известные функции. Для конкретного рабочего места агент проверяет вкладки в контексте проекта, затем ищет нужную кнопку через `get_modplus_tools` или `get_bimstarter_tools`. Доступность зависит от версии, лицензии, документа и текущего режима Revit.

## ModPlus

[Каталог 2027](../ClaudeRevit/Standards/ModPlus2027.json) содержит 86 модулей, из них 84 доступны в снимке 2027. В нём 215 объявленных команд. Запуск через ленту предусмотрен для Revit 2027. Имена операций в последнем столбце можно использовать с `run_modplus_headless` в режиме `native`. Это 32 самостоятельные операции Revit API для 27 модулей. Для вызова оригинальных методов нужна совместимая загруженная библиотека. [Ограничения и способы запуска](modplus-headless.md).

| Модуль | ID | В снимке 2027 | Команд | Встроенные операции |
|---|---|---|---:|---|
| Выравнивание видов | mprAlignViews | да | 3 | align_viewport_centers |
| Квартирография | mprApartmentBuildingLayout | да | 4 | — |
| Виды квартир | mprApartmentViews | да | 1 | — |
| Базовый уровень | mprBaseLevel | да | 1 | — |
| Армирование балок | mprBeamsReinforcement | да | 1 | — |
| Разбивка слоев | mprBreakLayers | да | 1 | — |
| CAD менеджер | mprCADmanager | да | 1 | — |
| Очистка модели | mprCleaner | да | 2 | delete_elements |
| Раскраска элементов | mprColorizer | да | 1 | set_element_color |
| Армирование колонн | mprColumnsReinforcement | да | 1 | — |
| Команды | mprCommands | да | 3 | — |
| Контекстный фильтр | mprContextFilter | да | 2 | — |
| Копировать по кривой | mprCopyAlongCurve | да | 1 | divide_curve, copy_along_curve |
| Копировать обрезку вида | mprCopyCropBox | да | 1 | copy_crop_box |
| Копировать элементы | mprCopyElementsToOpenDocuments | да | 1 | — |
| Копировать значения | mprCopyParameterValues | нет | 0 | copy_parameter_values |
| Копировать листы в документы | mprCopySheetsToOpenDocuments | да | 1 | — |
| Фильтры видов | mprCopyViewTemplateFilters | да | 1 | copy_view_filters |
| Смещение размеров | mprDimBias | да | 3 | — |
| Размеры вдоль линии | mprDimByLine | да | 1 | — |
| Высотные отметки | mprElevations | да | 2 | — |
| Идентичные витражи | mprEqualCurtainWalls | да | 1 | — |
| Импорт из Excel | mprExcelImport | да | 2 | — |
| Экспорт в Excel | mprExportToExcel | да | 1 | — |
| Наружные размеры на плане | mprExteriorPlanDimensions | да | 1 | — |
| Исправление дубликатов | mprFamilyDuplicateFixer | да | 1 | — |
| Обрезка вида | mprFastViewCut | да | 2 | — |
| Избранные виды | mprFavoriteViews | да | 1 | — |
| Выбор по фильтру | mprFilterSelection | да | 1 | — |
| Поиск и замена | mprFindAndReplace | да | 1 | replace_parameter_text |
| Отзеркаленные семейства | mprFlipped | да | 1 | inspect_flipped |
| Пол по помещению | mprFloorByRoom | нет | 0 | create_floors_by_rooms |
| Заменить шрифт | mprFontReplacer | да | 1 | set_text_type_font |
| Разделить по высоте | mprHeightSplitter | да | 1 | — |
| Размеры на плане | mprInteriorPlanDimensions | да | 1 | — |
| Соединение элементов | mprJoin | да | 1 | join_geometry, unjoin_geometry, switch_join_order |
| Менеджер связей | mprLinksManager | да | 1 | — |
| Менеджер материалов | mprMaterialManager | да | 1 | — |
| MEP выравнивание | mprMEPAlign | да | 5 | — |
| MEP соединения | mprMEPConnect | да | 6 | — |
| MEP копирование | mprMEPCopy | да | 3 | — |
| Обход пересечений | mprMepElementsBender | да | 1 | — |
| MEP вращение | mprMEPRotate | да | 3 | — |
| MEP разделение | mprMEPSplit | да | 1 | — |
| Объединить размеры | mprMergeDims | да | 1 | — |
| Сравнение моделей | mprModelCompare | да | 1 | — |
| Связь параметров | mprNestedFamilyParamsTransfer | да | 1 | — |
| Примечания | mprNotes | да | 1 | create_text_note |
| Нумерация | mprNumbering | да | 1 | number_elements |
| Менеджер переопределения графики | mprOverrideGraphicManager | да | 1 | clear_element_overrides |
| Параметры | mprParameters | да | 2 | set_parameters |
| Параметризация | mprParametrization | да | 2 | — |
| Штриховки | mprPatterns | да | 1 | — |
| Стадии | mprPhases | да | 1 | list_phases, assign_phases |
| Вес пластин | mprPlateWeight | да | 1 | — |
| Арматура как тело | mprRebarSolidAndVisible | да | 1 | set_rebar_unobscured |
| Утилиты работы с арматурой | mprRebarTools | да | 6 | — |
| Пакетное переименование | mprRenameInFamily | да | 1 | — |
| Объем помещений | mprRoomColorVolume | да | 1 | — |
| Отделка помещений | mprRoomFinishing | да | 3 | — |
| Поиск в спецификациях | mprScheduleLookup | да | 1 | read_schedule_cells |
| Аннотирование сечений | mprSectionAnnotation | да | 1 | — |
| Дубликатор листов | mprSheetCopy | да | 1 | — |
| Экспорт листов | mprSheetExport | да | 3 | — |
| Нумератор листов | mprSheetRenumber | да | 1 | renumber_sheets |
| Армирование плит | mprSlabsReinforcement | да | 1 | — |
| Разбить размеры | mprSplitDimChain | да | 1 | — |
| Разделение арматуры | mprSplitRebar | да | 1 | — |
| Траектории лестниц | mprStairArrows | да | 1 | — |
| Структуру в параметр | mprStructureToParameter | да | 2 | — |
| Сумма параметров | mprSumParameters | да | 1 | modplus_sum_parameters (отдельный адаптер) |
| Элементы без марок | mprTagless | да | 1 | — |
| Утилиты | mprTools | да | 90 | — |
| Топотело-перекрытие | mprToposolidFloorConverter | да | 1 | convert_floors_toposolids |
| Менеджер типоразмеров | mprTypeManager | да | 1 | change_element_type |
| Показать виды на 3D | mprViewColorOn3D | да | 1 | — |
| Дубликатор видов | mprViewCopy | да | 1 | duplicate_views |
| 3D подрезка | mprViewIn3D | да | 1 | — |
| Секущий диапазон | mprViewRange | да | 1 | set_view_range |
| Синхронизация видов | mprViewSync | да | 1 | — |
| Видимость | mprVisibility | да | 2 | set_element_visibility |
| Армирование стен | mprWallsReinforcement | да | 1 | — |
| Развертки стен | mprWallSweep | да | 1 | — |
| Менеджер предупреждений | mprWarningViewer | да | 1 | list_warnings |
| Рабочие наборы | mprWorksets | да | 3 | list_worksets, assign_workset |
| Сторона света | mprWorldOrientation | да | 1 | — |

## BIM‑STARTER

[Каталог](../ClaudeRevit/Standards/BimStarterTools.json) содержит 63 команды, из них 58 отмечены как кнопки ленты. Для 10 есть прямая операция, для 26 предусмотрена последовательность инструментов, для 19 покрыта часть задачи, 8 требуют оригинального плагина. Для частичного покрытия всегда проверяйте недостающие шаги.

| Команда | ID | Лента | Поддержка | Инструменты и операции |
|---|---|---|---|---|
| О программе | AboutBimstarter.CommandAbout | да | плагин | — |
| АР параметризатор | ArchParametrisation.CmdArchParametrisation | да | последовательность | derive_parameters, get_element_hosts |
| Авто вырезание | AutoJoinCut.CommandAutoCut | да | прямая | bimstarter_model_tools, cut |
| Авто сое- динение | AutoJoinCut.CommandAutoJoin | да | последовательность | auto_join_geometry |
| Авторазделение | AutoJoinCut.CommandBatchUnjoin | да | прямая | bimstarter_model_tools, unjoin |
| CommandBeamDisallowJoin | AutoJoinCut.CommandBeamDisallowJoin | нет | прямая | bimstarter_model_tools, beam_end_joins |
| Врезка | AutoJoinCut.CommandCreateCope | да | прямая | bimstarter_model_tools, cope |
| Задать приоритет | AutoJoinCut.CommandJoinByOrder | да | прямая | bimstarter_model_tools, join_order |
| Autonumber | Autonumber.Command | да | последовательность | autonumber_elements |
| Печать | BatchPrintYay.CommandBatchPrint | да | последовательность | batch_export_sheets, export_pdf |
| Обновить спец-и | BatchPrintYay.CommandRefreshSchedules | да | прямая | bimstarter_model_tools, refresh_schedules |
| AvailableButtonInFamily | ClearUnusedGUIDs.AvailableButtonInFamily | нет | плагин | — |
| Добавить параметр | ClearUnusedGUIDs.CommandAddParameters | да | последовательность | add_shared_family_parameter |
| Добавить по аналогу | ClearUnusedGUIDs.CommandAddParamsByAnalog | да | последовательность | analyze_family_structure, get_shared_parameter_catalog, add_shared_family_parameter |
| Очистить GUID | ClearUnusedGUIDs.CommandClear | да | частичная | get_project_standards, delete_elements_checked |
| Свернуть ВРС | SchedulesTools.CommandCollapseRebarSchedule | да | частичная | create_schedule, get_project_standards |
| Настройка ВРС | SchedulesTools.CommandCollapseSettings | да | плагин | — |
| Ведомость спецификаций | SchedulesTools.CommandCreateTable | да | частичная | create_schedule, add_schedule_field, create_text_note, create_detail_line |
| Ревизии | SchedulesTools.CommandRevisionClouds | да | последовательность | create_revision, create_revision_cloud |
| Autonumber | ColumnsParametrisation.Command | да | последовательность | derive_parameters, autonumber_elements |
| Autonumber | DrawingsGenerator.Command | нет | частичная | generate_sheet_set, create_section, create_schedule |
| Autonumber | FixSlowFile.Command | да | частичная | diagnose_model, clean_model, delete_elements_checked |
| Autonumber | GroupedAssembly.Command | да | частичная | create_assembly, create_group, generate_sheet_set |
| Autonumber | IngradParametrisation.Command | да | частичная | derive_parameters, get_project_standards |
| Записать в связь | LinkWriter.CommandWriteLink | да | частичная | query_linked_elements, set_parameter |
| Autonumber | ParameterWriter.Command | да | последовательность | bimstarter_model_tools, derive_parameters, copy_parameters |
| Супер-кисточка | ParameterWriter.CommandPropertiesCopy | да | последовательность | bimstarter_model_tools, derive_parameters, copy_parameters |
| Заполнить по виду | ParameterWriter.CommandWriteView | да | последовательность | bimstarter_model_tools, derive_parameters, copy_parameters |
| Autonumber | PartsParametrisation.Command | да | последовательность | derive_parameters, get_element_hosts |
| Срубка | PilesCoords.PileCutCommand | да | частичная | autonumber_elements, derive_parameters, export_element_coordinates |
| Диапазоны | PilesCoords.PilesCalculateRangeCommand | да | частичная | autonumber_elements, derive_parameters, export_element_coordinates |
| Отметки | PilesCoords.PilesElevationCommand | да | частичная | autonumber_elements, derive_parameters, export_element_coordinates |
| Номера свай | PilesCoords.PilesNumberingCommand | да | частичная | autonumber_elements, derive_parameters, export_element_coordinates |
| Настройки | PilesCoords.SettingsCommand | да | плагин | — |
| Autonumber | ProjectStageCalculation.Command | нет | частичная | get_project_standards, derive_parameters |
| Autonumber | RebarParametrisation.Command | да | последовательность | bimstarter_model_tools, propagate_host_parameters |
| Вед-ть эскизов | RebarSketch.CommandCreatePictures | да | последовательность | get_rebar_shape_sketch, create_rebar_schedule_images |
| Конструктор форм | RebarSketch.CommandFormGenerator | да | частичная | get_rebar_shape_sketch, create_family_form |
| Марка | RebarTools.CommandAreaMark | да | последовательность | get_rebar_in_host, tag_elements, bimstarter_model_tools, propagate_host_parameters |
| Взорвать | RebarTools.CommandExplode | да | частичная | bimstarter_model_tools, explode_rebar_set |
| Скрыть | RebarTools.CommandRebarPresentation | да | прямая | bimstarter_model_tools, rebar_display |
| Графика стержней | RebarTools.CommandRebarVisibility | да | прямая | bimstarter_model_tools, rebar_display |
| Стены | RevitAreaReinforcement.CommandCreateAreaRebar | да | последовательность | create_area_reinforcement, create_rebar_geometry |
| Плиты | RevitAreaReinforcement.CommandCreateFloorRebar | да | последовательность | create_area_reinforcement, create_path_reinforcement, create_rebar_geometry |
| Ремонт | RevitAreaReinforcement.CommandRestoreRebarArea | да | частичная | get_rebar_in_host, create_area_reinforcement |
| Autonumber | RevitElementsElevation.Command | да | последовательность | derive_parameters, export_element_coordinates |
| Настройки | RevitElementsElevation.CommandConfig | да | плагин | — |
| Autonumber | RevitGraphicsOverride.Command | да | последовательность | set_color_override, color_elements_by_parameter, reset_view_overrides |
| Autonumber | RevitPlatesWeight.Command | да | последовательность | calculate_weight, get_material_quantities |
| Удалить фильтры | RevitViewFilters.CommandBatchDelete | да | прямая | bimstarter_model_tools, remove_view_filters |
| Создать фильтры | RevitViewFilters.CommandCreate | да | последовательность | create_view_filter, apply_filter_to_view |
| Раскрасить | RevitViewFilters.CommandViewColoring | да | последовательность | color_elements_by_parameter, create_view_filter, apply_filter_to_view |
| Высота стен | RevitViewFilters.CommandWallHatch | да | частичная | create_view_filter, apply_filter_to_view, set_color_override |
| Autonumber | RevitWorksets.Command | да | последовательность | list_worksets, assign_worksets |
| Проверить | RibbonBimStarter.CommandCheckFamilies | да | частичная | audit_bimstarter_families, analyze_family_structure, flex_family |
| CommandFamilySettings | RibbonBimStarter.CommandFamilySettings | нет | плагин | — |
| Карточка семейства | RibbonBimStarter.CommandShowFamilyInfo | да | частичная | audit_bimstarter_families, analyze_family_structure |
| Библиотека семейств | RibbonBimStarter.CommandShowPane | да | плагин | — |
| Загрузить в базу | RibbonBimStarter.CommandUploadFamily | да | плагин | — |
| Autonumber | SelectHost.Command | да | последовательность | get_element_hosts |
| Открыть листы | ViewsSheetsTools.CommandOpenSheets | да | последовательность | query_elements, set_active_view |
| Задать номер | ViewsSheetsTools.CommandSetNumber | да | последовательность | get_sheet_views, set_parameter |
| Копир-ть шаблоны | ViewsSheetsTools.CommandViewTemplate | да | прямая | bimstarter_model_tools, apply_view_template |

## Окна плагинов

После проверки с `preview=true` агент может вызвать `run_modplus_command` или `run_bimstarter_command`. Поле `posted` подтверждает только постановку в очередь. После закрытия окна агенту нужно проверить изменения в модели.

Если в настройках включён Computer Use, `plugin_dialog` получает временный доступ к одному модальному окну Revit после запуска команды. Каждый снимок и каждое действие требуют подтверждения. Поддерживаются кнопки, переключатели, выбор и именованные поля Windows UI Automation. Нестандартные элементы, немодальные окна и ручной выбор объектов могут потребовать участия пользователя.
