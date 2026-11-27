using Duckov.Modding;
using Duckov.Scenes;
using Duckov.UI;
using Duckov.Utilities;
using HarmonyLib;
using ItemStatsSystem;
using ItemStatsSystem.Stats;
using NodeCanvas.Tasks.Actions;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace MonsterSpawnModule
{
    // 新增：敌人属性修改器核心类 - 参考绝密mod实现
    public static class EnemyStatModifier
    {
        private static Dictionary<CharacterMainControl, (float hpMult, float dmgMult, float spdMult)> modifiedEnemies = new Dictionary<CharacterMainControl, (float, float, float)>();

        /// <summary>
        /// 应用敌人属性倍率 - 修复版本
        /// </summary>
        public static void ApplyEnemyMultipliers(CharacterMainControl cmc, float hpMult, float dmgMult, float spdMult = 1f)
        {
            if (!cmc) return;

            // 先清理已销毁的敌人记录
            CleanupDestroyedEnemies();

            // 检查是否已经用相同的倍率修改过这个敌人
            if (modifiedEnemies.ContainsKey(cmc))
            {
                var previousMultipliers = modifiedEnemies[cmc];
                if (Mathf.Approximately(previousMultipliers.hpMult, hpMult) &&
                    Mathf.Approximately(previousMultipliers.dmgMult, dmgMult) &&
                    Mathf.Approximately(previousMultipliers.spdMult, spdMult))
                {
                    return;
                }
            }

            Health health = cmc.Health;
            if (!health) return;

            try
            {
                FieldInfo field = typeof(Health).GetField("item", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object item = ((field != null) ? field.GetValue(health) : null);
                if (item == null) return;

                MethodInfo getStat = item.GetType().GetMethod("GetStat", new Type[] { typeof(string) });
                if (getStat == null) return;

                // 先移除之前的修改器（如果存在）
                if (modifiedEnemies.ContainsKey(cmc))
                {
                    RemoveModifiersFromStats(cmc, item, getStat);
                }

                // 应用新的修改器
                AddModifierToStat("MaxHealth", hpMult, cmc, item, getStat);
                AddModifierToStat("WalkSpeed", spdMult, cmc, item, getStat);
                AddModifierToStat("RunSpeed", spdMult, cmc, item, getStat);
                AddModifierToStat("GunDamageMultiplier", dmgMult, cmc, item, getStat);
                AddModifierToStat("MeleeDamageMultiplier", dmgMult, cmc, item, getStat);

                // 更新当前生命值到新的最大值
                health.SetHealth(health.MaxHealth);

                // 记录修改信息
                modifiedEnemies[cmc] = (hpMult, dmgMult, spdMult);

                Debug.Log($"[EnemyStatModifier] Applied multipliers to {cmc.name}: HP={hpMult:F1}x, DMG={dmgMult:F1}x, SPD={spdMult:F1}x");
            }
            catch (Exception arg)
            {
                Debug.LogError(string.Format("[EnemyStatModifier] ApplyEnemyMultipliers error: {0}", arg));
            }
        }

        /// <summary>
        /// 移除之前的属性修改器
        /// </summary>
        private static void RemoveModifiersFromStats(CharacterMainControl cmc, object item, MethodInfo getStat)
        {
            try
            {
                string[] statNames = { "MaxHealth", "WalkSpeed", "RunSpeed", "GunDamageMultiplier", "MeleeDamageMultiplier" };

                foreach (string statName in statNames)
                {
                    object statObj = getStat.Invoke(item, new object[] { statName });
                    if (statObj != null)
                    {
                        MethodInfo clearModifiersMethod = statObj.GetType().GetMethod("ClearModifiers", new Type[] { typeof(UnityEngine.Object) });
                        if (clearModifiersMethod != null)
                        {
                            clearModifiersMethod.Invoke(statObj, new object[] { cmc });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EnemyStatModifier] Failed to remove modifiers: {ex.Message}");
            }
        }

        /// <summary>
        /// 为属性添加修改器
        /// </summary>
        private static void AddModifierToStat(string key, float mult, CharacterMainControl cmc, object item, MethodInfo getStat)
        {
            try
            {
                object statObj = getStat.Invoke(item, new object[] { key });
                if (statObj != null)
                {
                    MethodInfo addModifierMethod = statObj.GetType().GetMethod("AddModifier", new Type[] { typeof(Modifier) });
                    if (addModifierMethod != null)
                    {
                        float modifierValue = mult - 1f;
                        if (!Mathf.Approximately(modifierValue, 0f))
                        {
                            addModifierMethod.Invoke(statObj, new object[]
                            {
                                new Modifier(ModifierType.PercentageMultiply, modifierValue, cmc)
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EnemyStatModifier] Failed to add modifier to {key}: {ex.Message}");
            }
        }

        /// <summary>
        /// 清理已销毁敌人的记录
        /// </summary>
        public static void CleanupDestroyedEnemies()
        {
            var keysToRemove = new List<CharacterMainControl>();
            foreach (var kvp in modifiedEnemies)
            {
                if (kvp.Key == null)
                {
                    keysToRemove.Add(kvp.Key);
                }
            }

            foreach (var key in keysToRemove)
            {
                modifiedEnemies.Remove(key);
            }
        }
    }

    public class ModBehaviour : Duckov.Modding.ModBehaviour
    {
        #region 配置参数
        private int _teammateCount = 2;
        private float _checkInterval = 10f;
        private float _respawnDelay = 10f;
        private float _positionAdjustThreshold = 30f;
        private float _followDistance = 12f;

        // 新增：跟随阻断计时器
        public static float TeammateFollowBlockTimer = 0f;

        // 新增：贪吃的狗特殊队友功能
        private bool _enableGreedyRat = false;
        private AICharacterController _greedyRatTeammate = null;
        private float _ratAutoPickupInterval = 10f; // 修改：狗狗自动拾取间隔改为10秒
        private float _lastRatPickupTime = 0f;
        private float _ratShareChance = 0.25f; // 25%概率共享物资

        // 新增：狗功能开关 - 默认关闭
        private bool _enableDogFunction = false;

        // 贪吃的狗专属文本
        private List<string> _ratPickupTexts = new List<string>()
        {
            "狗狗我先吃了！", "还打架呢？物资我炫完了", "这个好吃，狗狗收下了",
            "狗狗发现好东西！", "嘿嘿，都是我的", "狗狗的囤货时间到",
            "这个看起来真香", "狗狗的收藏+1", "好吃的都归狗狗"
        };

        private List<string> _ratRefuseTexts = new List<string>()
        {
            "不给不给，这是我的！", "狗狗凭本事捡的，凭什么给你", "想都别想，狗狗的！",
            "我自己都不够吃呢", "狗狗辛辛苦苦捡的", "这是我的宝贝！",
            "想抢狗狗的粮食？没门！", "狗狗的，狗狗的，都是狗狗的！"
        };

        private List<string> _ratShareTexts = new List<string>()
        {
            "给你上供了，别杀我！", "呜呜呜，分你一点", "狗狗忍痛割爱",
            "拿去吧，别欺负狗狗", "分你一半，别抢了", "狗狗大方一次",
            "看你可怜，分你点", "狗狗的珍藏，便宜你了"
        };

        private List<string> _ratSpecialTexts = new List<string>()
        {
            "狗狗出击！", "贪吃的狗来也！", "狗狗参上！",
            "有好吃的不？", "狗狗来帮忙了", "物资在哪里？狗狗来了"
        };

        // 新增：生成位置相关参数
        private float _spawnRadius = 5f;
        private float _minSpawnDistance = 2f;
        private int _maxSpawnAttempts = 5;
        private float _navMeshCheckDistance = 3f;

        // 复活限制
        private int _maxRespawnCount = 2;
        private int _maxTotalTeammates = 5;

        // 新增：随机文本列表
        private List<string> _pickupTexts = new List<string>()
        {
            "打赢开炫！舔包中.....", "发现好货！", "这波血赚！", "物资大丰收！", "兄弟们我先舔为敬！",
            "这把发了！", "好东西不少啊！", "舔包时间到！", "战利品归我了！", "这包真肥！",
            "搜刮一下！", "看看有什么好东西", "物资我来啦！", "这波不亏！", "发财了发财了！"
        };

        private List<string> _healTexts = new List<string>()
        {
            "正帮我架一下枪，我在打药", "治疗一下，马上回来", "回个血，稍等", "我需要治疗！", "打药中，别急",
            "医疗包启动！", "恢复一下状态", "血量告急，治疗一下", "等我打个药", "紧急治疗！",
            "需要医疗援助", "自己动手丰衣足食", "医疗兵...哦我就是", "治疗不能停", "回血回血！"
        };

        private List<string> _coverTexts = new List<string>()
        {
            "收到，我来掩护你！", "我来架枪！", "放心冲，我掩护！", "交给我来掩护！", "我来断后！",
            "掩护就位！", "我来看住这个方向！", "安全交给我！", "我来盯住这边！", "掩护射击准备！",
            "我来保护侧翼！", "后方安全我来负责！", "你们冲，我架枪！", "掩护任务收到！", "我来守护后方！"
        };

        private List<string> _moveTexts = new List<string>()
        {
            "收到，我这就去！", "明白，正在移动！", "好的，马上到位！", "正在前往目标点！", "移动中！",
            "收到指令，开始移动！", "正在执行命令！", "马上到达位置！", "行动开始！", "正在推进！",
            "遵命，长官！", "正在改变位置！", "重新部署中！", "转移阵地！", "快速机动！"
        };

        private List<string> _reloadTexts = new List<string>()
        {
            "正在换弹", "换弹中，掩护我", "补充弹药！", "换弹，保持警戒", "弹药更新！",
            "重新装填！", "换弹夹！", "装填弹药！", "子弹上膛！", "换弹进行时",
            "装填中，稍等", "弹药补给！", "换弹，别停下！", "重新装弹！", "准备新一轮射击！"
        };

        private List<string> _dropItemTexts = new List<string>()
        {
            "好枪兄弟，一人一个包！", "战利品分享时间！", "大家都有份！", "物资共享！", "战利品大放送！",
            "兄弟们来分装备！", "好东西要分享！", "战利品上交！", "物资分配中！", "装备共享时间！",
            "大家一起富！", "战利品见者有份！", "分享是美德！", "共同富裕！", "战利品大派送！"
        };

        private List<string> _haltTexts = new List<string>()
        {
            "立正！", "停止移动！", "原地待命！", "停止前进！", "保持位置！",
            "原地警戒！", "停止行动！", "待命状态！", "停止移动，保持警戒！", "原地防守！"
        };

        private List<string> _resumeTexts = new List<string>()
        {
            "解除立正！", "继续行动！", "恢复移动！", "前进！", "继续推进！",
            "行动继续！", "恢复任务！", "继续前进！", "解除待命！", "恢复作战！"
        };

        // 新增：鸭币检测与队友等级
        private bool _enableMoneyCheck = false; // 默认关闭
        private bool _hasMoneyChecked = false; // 是否已经进行过鸭币检测
        private int _moneyCostForUSEC = 20000;  // USEC队友需要的鸭币
        private int _moneyCostForRaider = 50000; // Raider队友需要的鸭币
        private int _moneyCostForBoss = 100000; // Boss队友需要的鸭币（新增）
        private int _moneyCostForLittleBoss = 200000; // 新增：LittleBoss需要的鸭币

        // 新增：LittleBoss属性提升阶梯记录
        private int _littleBossSteps = 0;

        // 队友等级枚举
        private enum TeammateLevel { Scav, USEC, Raider, Boss, LittleBoss } // 新增：LittleBoss等级
        private TeammateLevel _currentTeammateLevel = TeammateLevel.Scav;

        // 新增：不同等级的预设列表
        private List<CharacterRandomPreset> _scavPresets = new List<CharacterRandomPreset>();
        private List<CharacterRandomPreset> _usecPresets = new List<CharacterRandomPreset>();
        private List<CharacterRandomPreset> _raiderPresets = new List<CharacterRandomPreset>();

        // 新增：LittleBoss特殊预设
        private CharacterRandomPreset _littleBossPreset = null;

        // 新增：队友等级关键词
        private HashSet<string> _scavKeywords = new HashSet<string>()
        {
            "scav", "bandit", "cultist"
        };

        private HashSet<string> _usecKeywords = new HashSet<string>()
        {
            "usec", "bear", "pmc"
        };

        private HashSet<string> _raiderKeywords = new HashSet<string>()
        {
            "raider", "rogue", "marksman", "assault", "guard"
        };

        #endregion

        #region 实例变量
        private List<AICharacterController> _teammates = new List<AICharacterController>();
        private bool _hasSpawned = false;
        private bool _isRespawning = false;
        private bool _isInRaid = false;
        private bool _isSpawning = false;
        private Egg _eggPrefab;
        private List<CharacterRandomPreset> _validPresets = new List<CharacterRandomPreset>();
        private List<CharacterRandomPreset> _bossPresets = new List<CharacterRandomPreset>();
        private List<CharacterRandomPreset> _normalPresets = new List<CharacterRandomPreset>();
        private int _currentAliveCount = 0;
        private HashSet<AICharacterController> _spawnedAIs = new HashSet<AICharacterController>();

        // 性能优化
        private CharacterMainControl _cachedPlayerControl;
        private float _lastPositionCheckTime = 2f;
        private float _positionCheckInterval = 10f;

        // 复活计数
        private int _totalSpawnedCount = 0;
        private Dictionary<AICharacterController, int> _respawnCounts = new Dictionary<AICharacterController, int>();

        // 预制体初始化状态
        private bool _prefabsInitialized = false;
        private bool _isInitializingPrefabs = false;

        // 菜单系统变量
        private bool _showTeammateMenu = false;
        private bool _isTeammateMenuOpen = false;
        private GameObject _lastTeleportUI = null;
        private bool _teammateSpawnEnabled = true;

        // 菜单显示计时器
        private float _lastMenuShowTime = 0f;
        private float _menuShowInterval = 5f;

        // F2菜单控制
        private bool _f2MenuOpen = false;
        // 修改：增大F2窗口高度
        private Rect _f2MenuRect = new Rect(Screen.width - 420, 50, 400, 800);

        // 滑块临时变量
        private float _teammateCountSlider = 2f;
        private float _maxTotalTeammatesSlider = 6f;

        // 组排功能变量
        private bool _squadMode = false;
        private CharacterRandomPreset _squadPreset1 = null;
        private CharacterRandomPreset _squadPreset2 = null;
        private bool _showSquadSelection = false;
        private Vector2 _squadScrollPosition = Vector2.zero;

        // Boss刷新率控制 - 修改：默认设置为10%
        private float _bossSpawnChance = 0.1f;

        // 队友间隔控制
        private float _minTeammateDistance = 5f;
        private Dictionary<AICharacterController, Vector3> _assignedPositions = new Dictionary<AICharacterController, Vector3>();

        // F3命令功能
        private bool _teammatesHalted = false;
        private float _lastF3PressTime = 0f;
        private float _f3Cooldown = 1f;

        // Boss队友特殊处理
        private Dictionary<AICharacterController, bool> _bossTeammates = new Dictionary<AICharacterController, bool>();

        // 新增：Boss队友匹配控制 - 修改：默认设置为开启
        private bool _allowBossTeammates = true;

        // 新增：仅匹配鸭鸭队友控制 - 默认设置为开启
        private bool _onlyNormalTeammates = true;

        // Harmony实例
        private Harmony _harmony;

        // UI样式变量
        private GUIStyle _modernWindowStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _tabButtonStyle;
        private GUIStyle _tabButtonSelectedStyle;
        private GUIStyle _contentStyle;
        private GUIStyle _statusEnabledStyle;
        private GUIStyle _statusDisabledStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _sliderStyle;
        private GUIStyle _toggleStyle;
        private GUIStyle _smallButtonStyle;
        private GUIStyle _headerLabelStyle;
        private GUIStyle _largeStatusStyle;
        private GUIStyle _simpleMenuStyle;
        private GUIStyle _simpleToggleStyle;
        private GUIStyle _simpleLabelStyle;

        // 新增：传送台按钮样式
        private GUIStyle _teleportButtonStyle;
        private GUIStyle _teleportButtonActiveStyle;
        private GUIStyle _teleportButtonDisabledStyle;
        private GUIStyle _teleportLabelStyle;

        // 新增：HUD状态显示
        private bool _showTeammateHUD = true;
        private GUIStyle _hudBackgroundStyle;
        private GUIStyle _hudTeammateCardStyle;
        private GUIStyle _hudNameStyle;
        private GUIStyle _hudHealthStyle;
        private GUIStyle _hudStatusStyle;
        private GUIStyle _hudDistanceStyle;
        private GUIStyle _hudWeaponStyle;
        private GUIStyle _hudHealthBarBackgroundStyle;
        private GUIStyle _hudHealthBarForegroundStyle;

        private bool _guiStylesInitialized = false;

        // 在 #region 配置参数 部分添加宠物排除列表
        private HashSet<string> _excludedPetPresets = new HashSet<string>()
        {
            "PetPreset_NormaLPet",
            "PetPreset_",
            "Pet_",
            "NormaLPet",
            "Dog", // 新增：排除所有狗相关的预设
            "dog", // 新增：小写也排除
            "Canine", // 新增：排除犬类
            "Friendly" // 新增：排除友好NPC
        };

        // 无效AI检测
        private HashSet<string> _invalidAIPrefabs = new HashSet<string>()
        {
            "EnemyPreset_Boss_Deng_Wolf(Clone)",
            "EnemyPreset_Boss_Deng(Clone)",
            "EnemyPreset_Merchant_Test" // 新增：排除测试商人
        };

        // 新增：有问题的Boss预设列表（会产生噪音的Boss）
        private HashSet<string> _problematicBossPresets = new HashSet<string>()
        {
            "Boss_Deng_Wolf",
            "Boss_Deng",
            "Boss_Screamer",
            "Boss_Howler",
            "Storm" // 新增：排除所有风暴区Boss
        };

        // 新增：要排除的Boss预设关键字列表
        private HashSet<string> _excludedBossKeywords = new HashSet<string>()
        {
            "Storm", // 排除所有风暴区Boss
            "Deng"   // 新增：排除所有Deng相关的Boss
        };

        // 新增：鸭鸭队友关键词列表（scav, usec, raider等）
        private HashSet<string> _normalTeammateKeywords = new HashSet<string>()
        {
            "scav", "usec", "raider", "bear", "pmc", "bandit",
            "rogue", "cultist", "marksman", "assault", "guard"
        };

        // 性能计时器
        private float _lastControlKeyCheckTime = 0f;

        // 存储AI拾取的物品
        private HashSet<Item> _aiPickedItems = new HashSet<Item>();

        // 新增：文本弹出控制
        private bool _hasGuaranteedTextShown = false;

        // 新增：F2菜单滚动位置
        private Vector2 _f2ScrollPosition = Vector2.zero;

        // 新增：AI移动控制相关变量
        private Dictionary<AICharacterController, bool> _manualMoveInProgress = new Dictionary<AICharacterController, bool>();
        private Dictionary<AICharacterController, float> _manualMoveEndTime = new Dictionary<AICharacterController, float>();
        private float _manualMoveDuration = 3f; // 修改：手动移动持续3秒

        // 新增：队友编号和显示名称相关
        private Dictionary<AICharacterController, int> _teammateNumbers = new Dictionary<AICharacterController, int>();
        private int _teammateCounter = 0;
        private Dictionary<AICharacterController, string> _currentCommands = new Dictionary<AICharacterController, string>();

        // 移除：随机队友名称列表
        // 新增：队友名称前缀
        private string _normalTeammatePrefix = "鸭鸭";
        private string _usecTeammatePrefix = "雇佣鸭鸭";
        private string _raiderTeammatePrefix = "游荡鸭鸭";
        private string _bossTeammatePrefix = "BOSS鸭鸭";
        private string _littleBossTeammatePrefix = "绿玩鸭鸭";

        #endregion

        #region 初始化
        private void Start()
        {
            try
            {
                Debug.Log("野排/组排功能 生成随机敌人作为队友");

                // 初始化Harmony
                _harmony = new Harmony("MonsterSpawnModule.TeammateControl");
                _harmony.PatchAll();

                StartCoroutine(CheckGameStateRoutine());

                // 初始化菜单系统
                InitializeMenuSystem();

            }
            catch (Exception ex)
            {
                Debug.LogError($"模块加载失败: {ex.Message}");
            }
        }

        // 移除：初始化随机名称队列方法
        // 移除：打乱列表顺序方法
        // 移除：获取随机名称方法

        private void OnDisable()
        {
            // 卸载Harmony补丁
            _harmony?.UnpatchAll();
            Cleanup();
        }

        private void Update()
        {
            // 关键修复：添加F2和F3按键检测
            CheckF2Key();
            CheckF3Key();

            // 队友控制键检测 - 移除间隔限制，确保立即响应
            CheckTeammateControlKeys();

            // 新增：跟随阻断计时器更新
            if (TeammateFollowBlockTimer >= 0f)
            {
                TeammateFollowBlockTimer -= Time.deltaTime;
            }

            // 新增：贪吃的狗自动拾取功能
            if (_enableGreedyRat && _greedyRatTeammate != null && !IsAIDead(_greedyRatTeammate))
            {
                HandleGreedyRatBehavior();
            }

            if (!_isInRaid || !_hasSpawned) return;

            // 优化后的位置检查 - 延长检测间隔
            PerformPositionChecksWithInterval();

            if (Time.time - _lastPositionCheckTime >= _positionCheckInterval)
            {
                if (!_teammatesHalted)
                {
                    HandleTeammateFollow();
                }
                _lastPositionCheckTime = Time.time;
            }
        }

        // 新增：贪吃的狗行为处理
        private void HandleGreedyRatBehavior()
        {
            // 自动拾取功能
            if (Time.time - _lastRatPickupTime >= _ratAutoPickupInterval)
            {
                AutoPickupForRat();
                _lastRatPickupTime = Time.time;
            }
        }

        // 新增：狗狗自动拾取
        private void AutoPickupForRat()
        {
            if (_greedyRatTeammate == null || IsAIDead(_greedyRatTeammate)) return;

            // 搜索周围的物品 - 使用贪吃的狗专属搜索方法
            SearchAndPickupForRat(_greedyRatTeammate);

            // 显示专属文本
            string randomText = _ratPickupTexts[UnityEngine.Random.Range(0, _ratPickupTexts.Count)];
            _greedyRatTeammate.CharacterMainControl.PopText(randomText, -1f);

            Debug.Log("贪吃的狗自动拾取物资");
        }

        // 修改：MOD控制按键检测 - 修复侧键功能
        private void CheckTeammateControlKeys()
        {
            // 移除间隔限制，确保每次按键都能立即响应

            // 狗标中键 - 所有队友前进/进攻（使用改进版本）
            if (Input.GetKeyDown(KeyCode.Mouse2))
            {
                // 使用改进的方法，忽略距离限制
                TeammateGotoHereImproved(GetGroundPosition(), 5f);
            }

            // 修复：狗标侧键4或J键 - 只摸物资
            if (Input.GetKeyDown(KeyCode.Mouse4) || Input.GetKeyDown(KeyCode.J))
            {
                RandomTeammateSearchAndPickup();
            }

            // 修改：H键 - 所有队友打药
            if (Input.GetKeyDown(KeyCode.H))
            {
                AllTeammateHeal();
            }

            // 修复：狗标侧键3或K键 - 上交物品
            if (Input.GetKeyDown(KeyCode.Mouse3) || Input.GetKeyDown(KeyCode.K))
            {
                DropItemForAll();
            }

            // R键 - 全体换弹（保持不变）
            if (Input.GetKeyDown(KeyCode.R))
            {
                AllReload();
            }

            // 新增：F4键切换HUD显示
            if (Input.GetKeyDown(KeyCode.F4))
            {
                _showTeammateHUD = !_showTeammateHUD;
                ShowNotification(_showTeammateHUD ? "队友状态HUD已开启" : "队友状态HUD已关闭");
            }
        }

        // 初始化菜单系统
        private void InitializeMenuSystem()
        {
            _showTeammateMenu = false;
            _isTeammateMenuOpen = false;
            _teammateSpawnEnabled = true;
            _lastMenuShowTime = 0f;
            _f2MenuOpen = false;
            _squadMode = false;
            _teammatesHalted = false;

            // 初始化滑块值
            _teammateCountSlider = _teammateCount;
            _maxTotalTeammatesSlider = _maxTotalTeammates;

            // 修改：默认开启Boss队友匹配
            _allowBossTeammates = true;

            // 默认开启仅匹配鸭鸭队友
            _onlyNormalTeammates = true;

            // 新增：默认关闭鸭币检测
            _enableMoneyCheck = false;
            _hasMoneyChecked = false;
            _currentTeammateLevel = TeammateLevel.Scav;

            // 新增：初始化跟随阻断计时器
            TeammateFollowBlockTimer = 0f;

            // 新增：初始化贪吃的狗功能
            _enableGreedyRat = false;
            _greedyRatTeammate = null;
            _lastRatPickupTime = 0f;

            // 新增：默认关闭狗功能
            _enableDogFunction = false;

            // 新增：默认开启HUD显示
            _showTeammateHUD = true;

            // 新增：初始化队友编号系统
            _teammateCounter = 0;
            _teammateNumbers.Clear();
            _currentCommands.Clear();

            // 新增：初始化LittleBoss参数
            _littleBossSteps = 0;
        }

        // 初始化GUI样式 - 新增传送台按钮样式和HUD样式
        private void InitializeGUIStyles()
        {
            if (_guiStylesInitialized) return;

            try
            {
                // 主窗口样式 - 淡蓝色半透明背景
                _modernWindowStyle = new GUIStyle(GUI.skin.window);
                _modernWindowStyle.normal.background = CreateTexture(2, 2, new Color(0.3f, 0.5f, 0.8f, 0.85f));
                _modernWindowStyle.border = new RectOffset(12, 12, 12, 12);
                _modernWindowStyle.padding = new RectOffset(20, 20, 20, 20);

                // 标题样式
                _titleStyle = new GUIStyle(GUI.skin.label);
                _titleStyle.normal.textColor = new Color(0.2f, 0.8f, 1f, 1f);
                _titleStyle.fontSize = 20;
                _titleStyle.fontStyle = FontStyle.Bold;
                _titleStyle.alignment = TextAnchor.MiddleCenter;

                // 选项卡按钮样式
                _tabButtonStyle = new GUIStyle(GUI.skin.button);
                _tabButtonStyle.normal.background = CreateTexture(2, 2, new Color(0.2f, 0.3f, 0.4f, 0.8f));
                _tabButtonStyle.hover.background = CreateTexture(2, 2, new Color(0.3f, 0.5f, 0.7f, 0.9f));
                _tabButtonStyle.active.background = CreateTexture(2, 2, new Color(0.1f, 0.4f, 0.6f, 1f));
                _tabButtonStyle.normal.textColor = Color.white;
                _tabButtonStyle.fontSize = 14;
                _tabButtonStyle.padding = new RectOffset(12, 12, 8, 8);

                // 选中的选项卡样式
                _tabButtonSelectedStyle = new GUIStyle(_tabButtonStyle);
                _tabButtonSelectedStyle.normal.background = CreateTexture(2, 2, new Color(0.3f, 0.6f, 0.9f, 1f));

                // 内容区域样式
                _contentStyle = new GUIStyle(GUI.skin.box);
                _contentStyle.normal.background = CreateTexture(2, 2, new Color(0.2f, 0.2f, 0.25f, 0.9f));
                _contentStyle.border = new RectOffset(8, 8, 8, 8);
                _contentStyle.padding = new RectOffset(15, 15, 15, 15);

                // 卡片样式
                _cardStyle = new GUIStyle(GUI.skin.box);
                _cardStyle.normal.background = CreateTexture(2, 2, new Color(0.25f, 0.25f, 0.3f, 0.95f));
                _cardStyle.border = new RectOffset(6, 6, 6, 6);
                _cardStyle.padding = new RectOffset(12, 12, 12, 12);
                _cardStyle.margin = new RectOffset(5, 5, 5, 5);

                // 开关样式
                _toggleStyle = new GUIStyle(GUI.skin.toggle);
                _toggleStyle.normal.textColor = Color.white;
                _toggleStyle.fontSize = 14;

                // 状态指示器样式
                _statusEnabledStyle = new GUIStyle(GUI.skin.label);
                _statusEnabledStyle.normal.textColor = new Color(0.2f, 0.8f, 0.2f, 1f);
                _statusEnabledStyle.fontStyle = FontStyle.Bold;
                _statusEnabledStyle.fontSize = 14;

                _statusDisabledStyle = new GUIStyle(GUI.skin.label);
                _statusDisabledStyle.normal.textColor = new Color(0.8f, 0.2f, 0.2f, 1f);
                _statusDisabledStyle.fontStyle = FontStyle.Bold;
                _statusDisabledStyle.fontSize = 14;

                // 小按钮样式
                _smallButtonStyle = new GUIStyle(GUI.skin.button);
                _smallButtonStyle.normal.background = CreateTexture(2, 2, new Color(0.3f, 0.5f, 0.7f, 0.8f));
                _smallButtonStyle.hover.background = CreateTexture(2, 2, new Color(0.4f, 0.6f, 0.8f, 0.9f));
                _smallButtonStyle.active.background = CreateTexture(2, 2, new Color(0.2f, 0.4f, 0.6f, 1f));
                _smallButtonStyle.normal.textColor = Color.white;
                _smallButtonStyle.fontSize = 12;
                _smallButtonStyle.padding = new RectOffset(10, 10, 6, 6);

                // 大状态文字样式
                _largeStatusStyle = new GUIStyle(GUI.skin.label);
                _largeStatusStyle.normal.textColor = Color.white;
                _largeStatusStyle.fontSize = 14;
                _largeStatusStyle.fontStyle = FontStyle.Bold;

                // 标题标签样式
                _headerLabelStyle = new GUIStyle(GUI.skin.label);
                _headerLabelStyle.normal.textColor = Color.white;
                _headerLabelStyle.fontSize = 16;
                _headerLabelStyle.fontStyle = FontStyle.Bold;

                // 简单菜单样式 - 透明背景
                _simpleMenuStyle = new GUIStyle(GUI.skin.box);
                Texture2D simpleBgTexture = CreateTexture(2, 2, new Color(0f, 0f, 0f, 0f));
                _simpleMenuStyle.normal.background = simpleBgTexture;
                _simpleMenuStyle.border = new RectOffset(0, 0, 0, 0);

                // 简单菜单开关样式
                _simpleToggleStyle = new GUIStyle(GUI.skin.toggle);
                _simpleToggleStyle.normal.textColor = Color.white;
                _simpleToggleStyle.hover.textColor = Color.yellow;
                _simpleToggleStyle.active.textColor = Color.white;
                _simpleToggleStyle.fontSize = 16;
                _simpleToggleStyle.fontStyle = FontStyle.Bold;
                _simpleToggleStyle.fixedHeight = 25f;

                // 简单菜单标签样式
                _simpleLabelStyle = new GUIStyle(GUI.skin.label);
                _simpleLabelStyle.normal.textColor = Color.white;
                _simpleLabelStyle.fontSize = 14;
                _simpleLabelStyle.alignment = TextAnchor.MiddleLeft;

                // 新增：传送台按钮样式 - 匹配难度MOD的风格
                _teleportButtonStyle = new GUIStyle(GUI.skin.button);
                _teleportButtonStyle.normal.background = CreateTexture(2, 2, new Color(0.3f, 0.3f, 0.3f, 0.8f));
                _teleportButtonStyle.hover.background = CreateTexture(2, 2, new Color(0.4f, 0.4f, 0.4f, 0.9f));
                _teleportButtonStyle.active.background = CreateTexture(2, 2, new Color(0.2f, 0.2f, 0.2f, 1f));
                _teleportButtonStyle.normal.textColor = Color.white;
                _teleportButtonStyle.fontSize = 14; // 减小字体大小确保文本完整显示
                _teleportButtonStyle.fontStyle = FontStyle.Bold;
                _teleportButtonStyle.padding = new RectOffset(15, 15, 10, 10); // 调整内边距
                _teleportButtonStyle.alignment = TextAnchor.MiddleCenter;
                _teleportButtonStyle.wordWrap = true; // 允许文本换行
                _teleportButtonStyle.fixedHeight = 0f; // 移除固定高度，使用动态高度
                _teleportButtonStyle.fixedWidth = 0f;  // 移除固定宽度，使用动态宽度

                // 激活状态的传送台按钮样式
                _teleportButtonActiveStyle = new GUIStyle(_teleportButtonStyle);
                _teleportButtonActiveStyle.normal.background = CreateTexture(2, 2, new Color(0.2f, 0.6f, 0.2f, 0.9f));
                _teleportButtonActiveStyle.hover.background = CreateTexture(2, 2, new Color(0.3f, 0.7f, 0.3f, 1f));
                _teleportButtonActiveStyle.active.background = CreateTexture(2, 2, new Color(0.1f, 0.5f, 0.1f, 1f));

                // 禁用状态的传送台按钮样式
                _teleportButtonDisabledStyle = new GUIStyle(_teleportButtonStyle);
                _teleportButtonDisabledStyle.normal.background = CreateTexture(2, 2, new Color(0.6f, 0.2f, 0.2f, 0.7f));
                _teleportButtonDisabledStyle.hover.background = CreateTexture(2, 2, new Color(0.7f, 0.3f, 0.3f, 0.8f));
                _teleportButtonDisabledStyle.active.background = CreateTexture(2, 2, new Color(0.5f, 0.1f, 0.1f, 0.9f));

                // 传送台标签样式
                _teleportLabelStyle = new GUIStyle(GUI.skin.label);
                _teleportLabelStyle.normal.textColor = Color.white;
                _teleportLabelStyle.fontSize = 14;
                _teleportLabelStyle.fontStyle = FontStyle.Bold;
                _teleportLabelStyle.alignment = TextAnchor.MiddleCenter;

                // 新增：HUD样式 - 尺寸增大为原来的两倍
                InitializeHUDStyles();

                _guiStylesInitialized = true;
                Debug.Log("[队友MOD] GUI样式初始化完成 - 包含传送台按钮样式和HUD样式");
            }
            catch (Exception e)
            {
                Debug.LogError($"[队友MOD] GUI样式初始化失败: {e.Message}");
            }
        }

        // 新增：初始化HUD样式 - 尺寸增大为原来的两倍
        private void InitializeHUDStyles()
        {
            // HUD背景样式 - 半透明黑色背景，尺寸缩小到3/5
            _hudBackgroundStyle = new GUIStyle(GUI.skin.box);
            _hudBackgroundStyle.normal.background = CreateTexture(2, 2, new Color(0f, 0f, 0f, 0.6f));
            _hudBackgroundStyle.border = new RectOffset(10, 10, 10, 10); // 缩小边框
            _hudBackgroundStyle.padding = new RectOffset(12, 12, 12, 12); // 缩小内边距

            // 队友卡片样式 - 半透明深灰色，尺寸缩小到3/5
            _hudTeammateCardStyle = new GUIStyle(GUI.skin.box);
            _hudTeammateCardStyle.normal.background = CreateTexture(2, 2, new Color(0.1f, 0.1f, 0.1f, 0.8f));
            _hudTeammateCardStyle.border = new RectOffset(5, 5, 5, 5); // 缩小边框
            _hudTeammateCardStyle.padding = new RectOffset(10, 10, 10, 10); // 缩小内边距
            _hudTeammateCardStyle.margin = new RectOffset(3, 3, 3, 3); // 缩小外边距

            // 队友名称样式 - 字体缩小到3/5
            _hudNameStyle = new GUIStyle(GUI.skin.label);
            _hudNameStyle.normal.textColor = Color.white;
            _hudNameStyle.fontSize = 14; // 缩小字体 (24 * 0.6 ≈ 14)
            _hudNameStyle.fontStyle = FontStyle.Bold;
            _hudNameStyle.alignment = TextAnchor.MiddleLeft;

            // 血量样式 - 字体缩小到3/5
            _hudHealthStyle = new GUIStyle(GUI.skin.label);
            _hudHealthStyle.normal.textColor = Color.white;
            _hudHealthStyle.fontSize = 13; // 缩小字体 (22 * 0.6 ≈ 13)
            _hudHealthStyle.alignment = TextAnchor.MiddleLeft;

            // 状态样式 - 字体缩小到3/5
            _hudStatusStyle = new GUIStyle(GUI.skin.label);
            _hudStatusStyle.normal.textColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            _hudStatusStyle.fontSize = 12; // 缩小字体 (20 * 0.6 = 12)
            _hudStatusStyle.alignment = TextAnchor.MiddleLeft;

            // 距离样式 - 字体缩小到3/5
            _hudDistanceStyle = new GUIStyle(GUI.skin.label);
            _hudDistanceStyle.normal.textColor = new Color(0.7f, 0.7f, 1f, 1f);
            _hudDistanceStyle.fontSize = 12; // 缩小字体 (20 * 0.6 = 12)
            _hudDistanceStyle.alignment = TextAnchor.MiddleRight;

            // 血条背景样式
            _hudHealthBarBackgroundStyle = new GUIStyle(GUI.skin.box);
            _hudHealthBarBackgroundStyle.normal.background = CreateTexture(2, 2, new Color(0.3f, 0.3f, 0.3f, 0.8f));

            // 血条前景样式（根据血量变色）
            _hudHealthBarForegroundStyle = new GUIStyle(GUI.skin.box);
            _hudHealthBarForegroundStyle.normal.background = CreateTexture(2, 2, new Color(0.2f, 0.8f, 0.2f, 0.9f));
            _hudHealthBarForegroundStyle.border = new RectOffset(0, 0, 0, 0);
        }

        // 创建纹理
        private Texture2D CreateTexture(int width, int height, Color color)
        {
            Texture2D texture = new Texture2D(width, height);
            Color[] pixels = new Color[width * height];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = color;
            }
            texture.SetPixels(pixels);
            texture.Apply();
            return texture;
        }

        private IEnumerator InitializePrefabsCoroutine()
        {
            if (_isInitializingPrefabs || _prefabsInitialized) yield break;

            _isInitializingPrefabs = true;
            Debug.Log("开始初始化预制体...");

            int attemptCount = 0;
            int maxAttempts = 20;

            while (!_prefabsInitialized && attemptCount < maxAttempts)
            {
                attemptCount++;

                bool eggFound = FindEggPrefab();
                bool presetFound = FindAllCharacterPresets();

                if (eggFound && presetFound && _validPresets.Count > 0)
                {
                    _prefabsInitialized = true;
                    Debug.Log($"成功初始化所有预制体，找到 {_validPresets.Count} 个敌人预设，尝试次数: {attemptCount}");
                    break;
                }
                else
                {
                    float waitTime = attemptCount <= 3 ? 5f * attemptCount : 15f;
                    Debug.Log($"等待{waitTime}秒后重试预制体初始化...");
                    yield return new WaitForSeconds(waitTime);
                }
            }

            if (!_prefabsInitialized)
            {
                Debug.LogError($"经过{maxAttempts}次尝试后仍未能初始化预制体，模块将无法工作");
            }

            _isInitializingPrefabs = false;
        }

        private bool FindEggPrefab()
        {
            try
            {
                Egg[] eggs = Resources.FindObjectsOfTypeAll<Egg>();
                if (eggs.Length > 0)
                {
                    _eggPrefab = eggs[0];
                    Debug.Log($"找到Egg预制体: {_eggPrefab.name}");
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"查找Egg预制体时出错: {ex.Message}");
                return false;
            }
        }

        private bool FindAllCharacterPresets()
        {
            try
            {
                CharacterRandomPreset[] allPresets = Resources.FindObjectsOfTypeAll<CharacterRandomPreset>();
                _validPresets.Clear();
                _bossPresets.Clear();
                _normalPresets.Clear();
                _scavPresets.Clear();    // 新增
                _usecPresets.Clear();    // 新增
                _raiderPresets.Clear();  // 新增
                _littleBossPreset = null; // 重置LittleBoss预设

                foreach (CharacterRandomPreset preset in allPresets)
                {
                    string presetName = preset.name.ToLower();

                    // 排除无效的预设
                    if (_invalidAIPrefabs.Contains(preset.name))
                    {
                        Debug.Log($"跳过无效预设: {preset.name}");
                        continue;
                    }

                    // 新增：排除测试商人预设
                    if (presetName.Contains("merchant_test"))
                    {
                        Debug.Log($"排除测试商人预设: {preset.name}");
                        continue;
                    }

                    // 新增：排除QuestGiver预设
                    if (presetName.Contains("questgiver"))
                    {
                        Debug.Log($"排除QuestGiver预设: {preset.name}");
                        continue;
                    }

                    // 新增：排除DummyEnemy预设
                    if (presetName.Contains("dummyenemy"))
                    {
                        Debug.Log($"排除DummyEnemy预设: {preset.name}");
                        continue;
                    }

                    // 新增：排除宠物预设
                    bool isPet = false;
                    foreach (string petKeyword in _excludedPetPresets)
                    {
                        if (presetName.Contains(petKeyword.ToLower()))
                        {
                            isPet = true;
                            Debug.Log($"排除宠物预设: {preset.name}");
                            break;
                        }
                    }
                    if (isPet) continue;

                    // 新增：排除有问题的Boss预设
                    bool shouldExclude = false;
                    foreach (string excludedKeyword in _excludedBossKeywords)
                    {
                        if (presetName.Contains(excludedKeyword.ToLower()))
                        {
                            shouldExclude = true;
                            Debug.Log($"排除有问题的Boss预设: {preset.name} (关键字: {excludedKeyword})");
                            break;
                        }
                    }
                    if (shouldExclude) continue;

                    // 新增：特别查找EnemyPreset_LittleBoss预设
                    if (presetName.Contains("littleboss"))
                    {
                        _littleBossPreset = UnityEngine.Object.Instantiate<CharacterRandomPreset>(preset);
                        _validPresets.Add(_littleBossPreset);
                        Debug.Log($"找到LittleBoss特殊预设: {preset.name}");
                        continue;
                    }

                    // 判断是否为Boss预设
                    bool isBoss = presetName.Contains("boss") || presetName.Contains("miniboss") ||
                                 presetName.Contains("tank") || presetName.Contains("leader");

                    CharacterRandomPreset presetCopy = UnityEngine.Object.Instantiate<CharacterRandomPreset>(preset);
                    _validPresets.Add(presetCopy);

                    if (isBoss)
                    {
                        _bossPresets.Add(presetCopy);
                        Debug.Log($"找到Boss预设: {preset.name}");
                    }
                    else
                    {
                        _normalPresets.Add(presetCopy);
                        Debug.Log($"找到普通预设: {preset.name}");

                        // 新增：按等级分类普通预设
                        bool categorized = false;

                        // 检查Raider关键词
                        foreach (string keyword in _raiderKeywords)
                        {
                            if (presetName.Contains(keyword))
                            {
                                _raiderPresets.Add(presetCopy);
                                Debug.Log($"分类为Raider预设: {preset.name}");
                                categorized = true;
                                break;
                            }
                        }
                        if (categorized) continue;

                        // 检查USEC关键词
                        foreach (string keyword in _usecKeywords)
                        {
                            if (presetName.Contains(keyword))
                            {
                                _usecPresets.Add(presetCopy);
                                Debug.Log($"分类为USEC预设: {preset.name}");
                                categorized = true;
                                break;
                            }
                        }
                        if (categorized) continue;

                        // 检查Scav关键词
                        foreach (string keyword in _scavKeywords)
                        {
                            if (presetName.Contains(keyword))
                            {
                                _scavPresets.Add(presetCopy);
                                Debug.Log($"分类为Scav预设: {preset.name}");
                                categorized = true;
                                break;
                            }
                        }

                        // 如果未分类，默认放入Scav列表
                        if (!categorized)
                        {
                            _scavPresets.Add(presetCopy);
                            Debug.Log($"默认分类为Scav预设: {preset.name}");
                        }
                    }
                }

                Debug.Log($"预设分类完成 - Scav: {_scavPresets.Count}, USEC: {_usecPresets.Count}, Raider: {_raiderPresets.Count}, Boss: {_bossPresets.Count}, LittleBoss: {(_littleBossPreset != null ? "找到" : "未找到")}");
                return _validPresets.Count > 0;
            }
            catch (Exception ex)
            {
                Debug.LogError($"查找角色预设时出错: {ex.Message}");
                return false;
            }
        }

        private CharacterRandomPreset GetRandomPreset()
        {
            if (_validPresets == null || _validPresets.Count == 0)
            {
                Debug.LogError("没有可用的敌人预设");
                return null;
            }

            // 组排模式：从保存的两个预设中随机选择
            if (_squadMode && (_squadPreset1 != null || _squadPreset2 != null))
            {
                return GetSquadPreset();
            }

            // 新增：如果开启了鸭币检测且仅匹配鸭鸭队友，则根据鸭币等级选择预设
            if (_enableMoneyCheck && _onlyNormalTeammates)
            {
                // 只在第一次生成时检测鸭币
                if (!_hasMoneyChecked)
                {
                    CheckMoneyAndSetLevel();
                }

                // 新增：LittleBoss特殊处理 - 20万鸭币必刷
                if (_currentTeammateLevel == TeammateLevel.LittleBoss && _littleBossPreset != null)
                {
                    Debug.Log($"鸭币等级: LittleBoss，强制选择预设: {_littleBossPreset.name}");
                    return _littleBossPreset;
                }

                // 根据鸭币等级返回对应的预设列表
                switch (_currentTeammateLevel)
                {
                    case TeammateLevel.LittleBoss: // 新增：LittleBoss等级
                        // 如果LittleBoss预设不存在，回退到Boss预设
                        if (_bossPresets.Count > 0)
                        {
                            int randomIndex = UnityEngine.Random.Range(0, _bossPresets.Count);
                            Debug.Log($"LittleBoss预设未找到，使用Boss预设: {_bossPresets[randomIndex].name}");
                            return _bossPresets[randomIndex];
                        }
                        break;

                    case TeammateLevel.Boss:
                        if (_bossPresets.Count > 0)
                        {
                            int randomIndex = UnityEngine.Random.Range(0, _bossPresets.Count);
                            Debug.Log($"鸭币等级: Boss，选择预设: {_bossPresets[randomIndex].name}");
                            return _bossPresets[randomIndex];
                        }
                        break;

                    case TeammateLevel.Raider:
                        if (_raiderPresets.Count > 0)
                        {
                            int randomIndex = UnityEngine.Random.Range(0, _raiderPresets.Count);
                            Debug.Log($"鸭币等级: Raider，选择预设: {_raiderPresets[randomIndex].name}");
                            return _raiderPresets[randomIndex];
                        }
                        break;

                    case TeammateLevel.USEC:
                        if (_usecPresets.Count > 0)
                        {
                            int randomIndex = UnityEngine.Random.Range(0, _usecPresets.Count);
                            Debug.Log($"鸭币等级: USEC，选择预设: {_usecPresets[randomIndex].name}");
                            return _usecPresets[randomIndex];
                        }
                        break;

                    case TeammateLevel.Scav:
                    default:
                        if (_scavPresets.Count > 0)
                        {
                            int randomIndex = UnityEngine.Random.Range(0, _scavPresets.Count);
                            Debug.Log($"鸭币等级: Scav，选择预设: {_scavPresets[randomIndex].name}");
                            return _scavPresets[randomIndex];
                        }
                        break;
                }

                // 如果对应等级的列表为空，回退到普通预设
                Debug.LogWarning($"鸭币等级 {_currentTeammateLevel} 的预设列表为空，使用普通预设");
            }

            // 原有的仅匹配鸭鸭队友逻辑
            if (_onlyNormalTeammates && _normalPresets.Count > 0)
            {
                List<CharacterRandomPreset> availableNormalPresets = GetNormalTeammatePresets();
                if (availableNormalPresets.Count > 0)
                {
                    int randomIndex = UnityEngine.Random.Range(0, availableNormalPresets.Count);
                    Debug.Log($"仅匹配鸭鸭队友模式，选择预设: {availableNormalPresets[randomIndex].name}");
                    return availableNormalPresets[randomIndex];
                }
                else
                {
                    Debug.LogWarning("仅匹配鸭鸭队友模式开启，但未找到合适的鸭鸭队友预设，使用普通预设");
                }
            }

            // 野排模式：根据Boss刷新率选择
            if (_bossPresets.Count > 0 && _normalPresets.Count > 0)
            {
                float randomValue = UnityEngine.Random.Range(0f, 1f);

                // 如果禁用了Boss队友，强制使用普通预设
                if (!_allowBossTeammates)
                {
                    int randomIndex = UnityEngine.Random.Range(0, _normalPresets.Count);
                    Debug.Log($"Boss队友已禁用，随机选择普通预设: {_normalPresets[randomIndex].name}");
                    return _normalPresets[randomIndex];
                }

                if (randomValue < _bossSpawnChance)
                {
                    int randomIndex = UnityEngine.Random.Range(0, _bossPresets.Count);
                    Debug.Log($"随机选择Boss预设: {_bossPresets[randomIndex].name} (几率: {_bossSpawnChance * 100}%)");
                    return _bossPresets[randomIndex];
                }
                else
                {
                    int randomIndex = UnityEngine.Random.Range(0, _normalPresets.Count);
                    Debug.Log($"随机选择普通预设: {_normalPresets[randomIndex].name} (几率: {(1 - _bossSpawnChance) * 100}%)");
                    return _normalPresets[randomIndex];
                }
            }
            else if (_normalPresets.Count > 0)
            {
                int randomIndex = UnityEngine.Random.Range(0, _normalPresets.Count);
                return _normalPresets[randomIndex];
            }
            else if (_bossPresets.Count > 0)
            {
                int randomIndex = UnityEngine.Random.Range(0, _bossPresets.Count);
                return _bossPresets[randomIndex];
            }
            else
            {
                int randomIndex = UnityEngine.Random.Range(0, _validPresets.Count);
                return _validPresets[randomIndex];
            }
        }

        // 新增：获取仅包含鸭鸭队友的预设列表（检测scav、usec、raider等关键词）
        private List<CharacterRandomPreset> GetNormalTeammatePresets()
        {
            List<CharacterRandomPreset> normalTeammates = new List<CharacterRandomPreset>();

            foreach (CharacterRandomPreset preset in _normalPresets)
            {
                if (preset == null) continue;

                string presetName = preset.name.ToLower();

                // 检查是否包含鸭鸭队友关键词
                foreach (string keyword in _normalTeammateKeywords)
                {
                    if (presetName.Contains(keyword))
                    {
                        normalTeammates.Add(preset);
                        Debug.Log($"找到鸭鸭队友预设: {preset.name} (关键词: {keyword})");
                        break;
                    }
                }
            }

            // 如果没有找到匹配关键词的预设，返回所有普通预设
            if (normalTeammates.Count == 0)
            {
                Debug.LogWarning("未找到匹配关键词的鸭鸭队友预设，返回所有普通预设");
                return _normalPresets;
            }

            return normalTeammates;
        }

        private CharacterRandomPreset GetSquadPreset()
        {
            List<CharacterRandomPreset> availablePresets = new List<CharacterRandomPreset>();

            if (_squadPreset1 != null) availablePresets.Add(_squadPreset1);
            if (_squadPreset2 != null) availablePresets.Add(_squadPreset2);

            if (availablePresets.Count == 0)
            {
                Debug.LogWarning("组排模式开启但未保存预设，使用随机预设");
                return GetRandomPreset();
            }

            int randomIndex = UnityEngine.Random.Range(0, availablePresets.Count);
            Debug.Log($"组排模式选择预设: {availablePresets[randomIndex].name}");
            return availablePresets[randomIndex];
        }

        private bool IsBossPreset(CharacterRandomPreset preset)
        {
            if (preset == null) return false;
            string presetName = preset.name.ToLower();
            return presetName.Contains("boss") || presetName.Contains("miniboss") ||
                   presetName.Contains("tank") || presetName.Contains("leader") ||
                   preset == _littleBossPreset; // 新增：LittleBoss也算Boss
        }

        private bool ArePrefabsReady()
        {
            return _prefabsInitialized && _eggPrefab != null && _validPresets != null && _validPresets.Count > 0;
        }

        private IEnumerator EnsurePrefabsInitialized()
        {
            if (ArePrefabsReady()) yield break;

            if (!_isInitializingPrefabs)
            {
                yield return StartCoroutine(InitializePrefabsCoroutine());
            }
            else
            {
                while (_isInitializingPrefabs)
                {
                    yield return new WaitForSeconds(2f);
                }
            }
        }
        #endregion

        #region 贪吃的狗特殊功能
        // 新增：生成贪吃的狗特殊队友
        private IEnumerator SpawnGreedyRat()
        {
            if (!_teammateSpawnEnabled || !ArePrefabsReady()) yield break;

            Vector3 spawnPosition = FindValidSpawnPosition();
            if (spawnPosition == Vector3.zero)
            {
                Debug.LogWarning("无法为贪吃的狗找到有效的生成位置");
                yield break;
            }

            // 强制使用Scav预设
            CharacterRandomPreset ratPreset = GetScavPresetForRat();
            if (ratPreset == null)
            {
                Debug.LogError("无法找到Scav预设用于生成贪吃的狗");
                yield break;
            }

            AICharacterController rat = SpawnAIUsingEggWithPreset(spawnPosition, ratPreset);

            if (rat != null && SetupTeammate(rat))
            {
                // 设置为贪吃的狗
                _greedyRatTeammate = rat;
                _teammates.Add(rat);
                _spawnedAIs.Add(rat);
                _totalSpawnedCount++;

                // 设置贪吃的狗标记
                SetupRatMarker(rat);

                // 显示特殊生成文本
                string spawnText = _ratSpecialTexts[UnityEngine.Random.Range(0, _ratSpecialTexts.Count)];
                rat.CharacterMainControl.PopText(spawnText, -1f);

                // 初始化复活计数
                _respawnCounts[rat] = 0;

                // 新增：为狗狗设置特殊名称
                _teammateNumbers[rat] = -1; // -1表示狗狗

                Debug.Log($"成功生成贪吃的狗特殊队友，使用预设: {ratPreset.name}");
            }

            yield return null;
        }

        // 新增：获取Scav预设给狗狗用
        private CharacterRandomPreset GetScavPresetForRat()
        {
            if (_scavPresets.Count > 0)
            {
                return _scavPresets[UnityEngine.Random.Range(0, _scavPresets.Count)];
            }
            else if (_normalPresets.Count > 0)
            {
                return _normalPresets[UnityEngine.Random.Range(0, _normalPresets.Count)];
            }
            return GetRandomPreset();
        }

        // 新增：使用指定预设生成AI
        private AICharacterController SpawnAIUsingEggWithPreset(Vector3 position, CharacterRandomPreset preset)
        {
            if (!ArePrefabsReady()) return null;

            CharacterMainControl player = _cachedPlayerControl ?? GetPlayerCharacterMainControl();
            if (player == null) return null;

            try
            {
                Egg egg = UnityEngine.Object.Instantiate<Egg>(_eggPrefab, position, Quaternion.identity);
                Vector3 spawnDirection = player.transform.forward;
                egg.Init(position, spawnDirection * 1f, player, preset, 0.001f);

                Debug.Log($"使用指定预设生成贪吃的狗: {preset.name}");

                return FindNewAI(position, 15f);
            }
            catch (Exception ex)
            {
                Debug.LogError("生成贪吃的狗时发生异常: " + ex.Message);
                return null;
            }
        }

        // 新增：设置贪吃的狗标记
        private void SetupRatMarker(AICharacterController rat)
        {
            // 添加标记组件以便Harmony补丁识别
            var ratMarker = rat.gameObject.AddComponent<RatMarkerComponent>();
            ratMarker.isGreedyRat = true;
        }

        // 新增：狗狗标记组件
        public class RatMarkerComponent : MonoBehaviour
        {
            public bool isGreedyRat = false;
        }

        // 修改：搜索拾取功能 - 对贪吃的狗特殊处理（30米搜索范围）
        private void SearchAndPickupForRat(AICharacterController ai)
        {
            // 贪吃的狗使用30米搜索范围
            float searchRadius = 30f;

            Collider[] colliders = new Collider[99999];
            int num = Physics.OverlapSphereNonAlloc(ai.CharacterMainControl.transform.position, searchRadius, colliders);

            for (int i = 0; i < num; i++)
            {
                try
                {
                    Collider collider = colliders[i];

                    // 检查战利品箱
                    var lootbox = collider.GetComponent<InteractableLootbox>();
                    if (lootbox != null && lootbox.Inventory != null && lootbox.Inventory.Content != null && lootbox.Inventory.Content.Count > 0)
                    {
                        List<Item> valuableItems = new List<Item>();
                        foreach (Item item in lootbox.Inventory.Content)
                        {
                            if (item.GetTotalRawValue() >= 0) // 可以根据需要调整价值阈值
                            {
                                valuableItems.Add(item);
                            }
                        }

                        for (int j = valuableItems.Count - 1; j >= 0; j--)
                        {
                            Item item = valuableItems[j];
                            try
                            {
                                if (ai.CharacterMainControl.CharacterItem.Inventory.GetFirstEmptyPosition(0) >= 0 &&
                                    ai.CharacterMainControl.PickupItem(item))
                                {
                                    // 使用辅助方法标记物品
                                    MarkItemAsAIPicked(item);

                                    // 显示专属文本
                                    string pickupText = _ratPickupTexts[UnityEngine.Random.Range(0, _ratPickupTexts.Count)];
                                    ai.CharacterMainControl.PopText(pickupText, -1f);
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                    else
                    {
                        // 检查可拾取物品
                        var pickup = collider.GetComponent<InteractablePickup>();
                        if (pickup != null && pickup.ItemAgent != null && pickup.ItemAgent.Item != null)
                        {
                            try
                            {
                                Item item = pickup.ItemAgent.Item;
                                if (ai.CharacterMainControl.CharacterItem.Inventory.GetFirstEmptyPosition(0) >= 0 &&
                                    item.GetTotalRawValue() >= 0 &&
                                    ai.CharacterMainControl.PickupItem(item))
                                {
                                    // 使用辅助方法标记物品
                                    MarkItemAsAIPicked(item);

                                    // 显示专属文本
                                    string pickupText = _ratPickupTexts[UnityEngine.Random.Range(0, _ratPickupTexts.Count)];
                                    ai.CharacterMainControl.PopText(pickupText, -1f);
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                }
                catch (Exception) { }
            }
        }

        // 修改：处理贪吃的狗物品丢弃
        private bool HandleRatItemDrop(AICharacterController rat)
        {
            if (rat == null || IsAIDead(rat)) return false;

            // 先显示文本，再执行丢弃操作
            bool willShare = UnityEngine.Random.Range(0f, 1f) <= _ratShareChance;

            if (willShare)
            {
                // 愿意共享
                string shareText = _ratShareTexts[UnityEngine.Random.Range(0, _ratShareTexts.Count)];
                rat.CharacterMainControl.PopText(shareText, -1f);

                // 然后执行丢弃
                DropSingleItem(rat);
                Debug.Log("贪吃的狗愿意共享物资");
                return true;
            }
            else
            {
                // 拒绝共享
                string refuseText = _ratRefuseTexts[UnityEngine.Random.Range(0, _ratRefuseTexts.Count)];
                rat.CharacterMainControl.PopText(refuseText, -1f);
                Debug.Log("贪吃的狗拒绝共享物资");
                return false;
            }
        }
        #endregion

        #region 鸭币检测功能
     
        private bool CheckAndDeductMoney(int cost)
        {
            try
            {
                Inventory inventory = CharacterMainControl.Main.CharacterItem.Inventory;
                int totalMoney = 0;
                List<Item> moneyItems = new List<Item>();

                // 查找所有类型ID为451的物品（游戏内的货币）
                for (int i = 0; i < inventory.Content.Count; i++)
                {
                    bool hasMoney = inventory.Content[i] != null && inventory.Content[i].TypeID == 451;
                    if (hasMoney)
                    {
                        totalMoney += inventory.Content[i].StackCount;
                        moneyItems.Add(inventory.Content[i]);
                    }
                }

                // 检查是否有足够鸭币
                bool hasEnoughMoney = totalMoney >= cost;
                bool result;
                if (hasEnoughMoney)
                {
                    // 扣除相应数量的货币
                    int remainingCost = cost;
                    for (int j = 0; j < moneyItems.Count; j++)
                    {
                        if (moneyItems[j].StackCount >= remainingCost)
                        {
                            moneyItems[j].StackCount -= remainingCost;
                            break;
                        }
                        else
                        {
                            remainingCost -= moneyItems[j].StackCount;
                            moneyItems[j].StackCount = 0;
                        }
                    }
                    result = true;
                    Debug.Log($"成功扣除 {cost} 鸭币，剩余鸭币: {totalMoney - cost}");
                }
                else
                {
                    result = false;
                    Debug.Log($"鸭币不足，需要 {cost}，当前只有 {totalMoney}");
                }
                return result;
            }
            catch (Exception ex)
            {
                Debug.LogError($"鸭币检查与扣除时出错: {ex.Message}");
                return false;
            }
        }

        // 获取玩家当前鸭币总数
        private int GetPlayerMoney()
        {
            try
            {
                Inventory inventory = CharacterMainControl.Main.CharacterItem.Inventory;
                int totalMoney = 0;

                for (int i = 0; i < inventory.Content.Count; i++)
                {
                    if (inventory.Content[i] != null && inventory.Content[i].TypeID == 451)
                    {
                        totalMoney += inventory.Content[i].StackCount;
                    }
                }
                return totalMoney;
            }
            catch (Exception ex)
            {
                Debug.LogError($"获取玩家鸭币时出错: {ex.Message}");
                return 0;
            }
        }

        // 鸭币检测并设置队友等级 - 修改：添加20万鸭币LittleBoss条件
        private void CheckMoneyAndSetLevel()
        {
            if (_hasMoneyChecked) return; // 只检测一次

            int playerMoney = GetPlayerMoney();
            Debug.Log($"检测玩家鸭币: {playerMoney}");

            // 新增：20万鸭币必刷LittleBoss队友
            if (playerMoney >= _moneyCostForLittleBoss)
            {
                // 先扣除基础20万
                if (CheckAndDeductMoney(_moneyCostForLittleBoss))
                {
                    _currentTeammateLevel = TeammateLevel.LittleBoss;
                    Debug.Log("鸭币足够，设置队友等级为 LittleBoss");

                    // 计算剩余的鸭币（扣除20万后）
                    int remainingMoney = playerMoney - _moneyCostForLittleBoss;

                    // 计算参数（每5万一个阶梯，向下取整）
                    _littleBossSteps = remainingMoney / 50000;

                    // 继续扣除参数*5万的鸭币
                    if (_littleBossSteps > 0)
                    {
                        int extraCost = _littleBossSteps * 50000;
                        if (CheckAndDeductMoney(extraCost))
                        {
                            Debug.Log($"额外扣除 {extraCost} 鸭币用于提升LittleBoss属性，参数: {_littleBossSteps}");
                        }
                        else
                        {
                            Debug.LogError("额外扣除鸭币失败，但已经设置了LittleBoss等级");
                        }
                    }

                    ShowNotification($"超级大款！已消费 {_moneyCostForLittleBoss + _littleBossSteps * 50000} 鸭币，为您分配专属绿玩！！");
                }
                else
                {
                    _currentTeammateLevel = TeammateLevel.Scav;
                    Debug.Log("扣款失败，系统已为你分配 Scav 队友");
                }
            }
            // 新增：10万鸭币必刷Boss队友
            else if (playerMoney >= _moneyCostForBoss)
            {
                if (CheckAndDeductMoney(_moneyCostForBoss))
                {
                    _currentTeammateLevel = TeammateLevel.Boss;
                    Debug.Log("鸭币足够，设置队友等级为 Boss");
                    ShowNotification($"大款啊你，已消费 {_moneyCostForBoss} 鸭币，为您分配超级打手！");
                }
                else
                {
                    _currentTeammateLevel = TeammateLevel.Scav;
                    Debug.Log("扣款失败，系统已为你分配 Scav 队友");
                }
            }
            else if (playerMoney >= _moneyCostForRaider)
            {
                if (CheckAndDeductMoney(_moneyCostForRaider))
                {
                    _currentTeammateLevel = TeammateLevel.Raider;
                    Debug.Log("鸭币足够，设置队友等级为 Raider");
                    ShowNotification($"有钱人，买！已扣除 {_moneyCostForRaider} 鸭币，已为您雇佣实验室游荡者");
                }
                else
                {
                    _currentTeammateLevel = TeammateLevel.Scav;
                    Debug.Log("凑战备的想要什么好队友？和Scav玩去吧");
                }
            }
            else if (playerMoney >= _moneyCostForUSEC)
            {
                if (CheckAndDeductMoney(_moneyCostForUSEC))
                {
                    _currentTeammateLevel = TeammateLevel.USEC;
                    Debug.Log("鸭币足够，设置队友等级为 USEC");
                    ShowNotification($"普通战备等级 扣除 {_moneyCostForUSEC} 鸭币，已为你匹配实力相近的雇佣兵 ");
                }
                else
                {
                    _currentTeammateLevel = TeammateLevel.Scav;
                    Debug.Log("凑战备的想要什么好队友？和Scav玩去吧");
                }
            }
            else
            {
                _currentTeammateLevel = TeammateLevel.Scav;
                Debug.Log("鸭币不足，使用默认 Scav 队友");
                ShowNotification("凑战备的想要什么好队友？和Scav玩去吧");
            }

            _hasMoneyChecked = true; // 标记为已检测
        }

        // 重置鸭币检测状态（每次进入新对局时调用）
        private void ResetMoneyCheck()
        {
            _hasMoneyChecked = false;
            _currentTeammateLevel = TeammateLevel.Scav;
            _littleBossSteps = 0; // 重置参数
        }
        #endregion

        #region 游戏状态检测
        private IEnumerator CheckGameStateRoutine()
        {
            while (true)
            {
                CheckGameState();
                yield return new WaitForSeconds(3f);
            }
        }

        private void CheckGameState()
        {
            bool wasInRaid = _isInRaid;
            _isInRaid = (IsInValidLevel() && !IsInBase());

            if (!wasInRaid && _isInRaid)
            {
                Debug.Log("检测到进入对局，开始生成AI队友");
                OnEnterRaid();
            }
            else if (wasInRaid && !_isInRaid)
            {
                Debug.Log("检测到离开对局，清空AI队友");
                OnExitRaid();
            }

            // 检测传送台UI - 只在基地中检测
            if (IsInBase())
            {
                CheckTeleportUI();
            }
            else
            {
                _showTeammateMenu = false;
                _isTeammateMenuOpen = false;
                _lastTeleportUI = null;
            }
        }

        private void OnEnterRaid()
        {
            _hasSpawned = false;
            _isSpawning = false;
            _isRespawning = false;
            _currentAliveCount = 0;
            _totalSpawnedCount = 0;
            _respawnCounts.Clear();
            _bossTeammates.Clear();
            ClearTeammates();

            // 新增：重置贪吃的狗
            _greedyRatTeammate = null;

            // 重置鸭币检测状态
            ResetMoneyCheck();

            _showTeammateMenu = false;
            _isTeammateMenuOpen = false;
            _lastTeleportUI = null;
            _f2MenuOpen = false;
            _showSquadSelection = false;
            _teammatesHalted = false;

            _cachedPlayerControl = GetPlayerCharacterMainControl();

            if (_teammateSpawnEnabled)
            {
                StartCoroutine(InitialSpawnRoutine());
            }
            else
            {
                Debug.Log("队友生成已关闭，跳过初始生成");
            }
        }

        private void OnExitRaid()
        {
            _isInRaid = false;
            _cachedPlayerControl = null;
            ClearTeammates();
        }

        // 修改：初始生成协程 - 添加贪吃的狗生成
        private IEnumerator InitialSpawnRoutine()
        {
            yield return StartCoroutine(EnsurePrefabsInitialized());

            if (!ArePrefabsReady())
            {
                Debug.LogError("无法生成队友：预制体未初始化");
                yield break;
            }

            yield return new WaitForSeconds(5f);

            string modeText = _squadMode ? "组排" : "野排";
            string normalOnlyText = _onlyNormalTeammates ? " [仅鸭鸭队友]" : "";
            string moneyCheckText = _enableMoneyCheck ? " [鸭币检测]" : "";
            string greedyRatText = _enableGreedyRat ? " [贪吃的狗]" : "";
            string dogFunctionText = _enableDogFunction ? " [狗功能开启]" : " [狗功能关闭]";
            Debug.Log($"开始生成 {_teammateCount} 个敌人队友 ({modeText}模式{normalOnlyText}{moneyCheckText}{greedyRatText}{dogFunctionText})");
            _isSpawning = true;

            // 新增：如果启用贪吃的狗，先生成它
            if (_enableGreedyRat)
            {
                yield return StartCoroutine(SpawnGreedyRat());
                yield return new WaitForSeconds(1f);
            }

            for (int i = 0; i < _teammateCount; i++)
            {
                if (!_isInRaid) break;

                yield return StartCoroutine(SpawnSingleTeammate(i, false));
                yield return new WaitForSeconds(1f);
            }

            _isSpawning = false;
            _hasSpawned = true;
            _currentAliveCount = CountAliveTeammates();

            Debug.Log($"初始生成完成，当前存活队友: {_currentAliveCount}/{_teammateCount}，总生成数: {_totalSpawnedCount}");
            StartCoroutine(StateCheckRoutine());
        }

        private IEnumerator StateCheckRoutine()
        {
            while (_isInRaid)
            {
                CheckAndMaintainTeammates();
                yield return new WaitForSeconds(_checkInterval);
            }
        }

        // 检测传送台UI
        private void CheckTeleportUI()
        {
            if (!IsInBase())
            {
                _showTeammateMenu = false;
                return;
            }

            GameObject teleportUI = FindTeleportUI();

            if (teleportUI != null && teleportUI != _lastTeleportUI)
            {
                float currentTime = Time.time;
                if (currentTime - _lastMenuShowTime >= _menuShowInterval)
                {
                    _isTeammateMenuOpen = true;
                    _lastTeleportUI = teleportUI;
                    _showTeammateMenu = true;
                    _lastMenuShowTime = currentTime;
                    Debug.Log("检测到传送台打开，立即显示队友菜单");
                }
                else
                {
                    Debug.Log($"距离上次显示菜单不足{_menuShowInterval}秒，跳过显示");
                }
            }
            else if (teleportUI == null && _isTeammateMenuOpen)
            {
                _isTeammateMenuOpen = false;
                _lastTeleportUI = null;
                _showTeammateMenu = false;
                Debug.Log("检测到传送台关闭，立即隐藏队友菜单");
            }
        }

        private GameObject FindTeleportUI()
        {
            try
            {
                return GameObject.Find("DestinationSelectionView");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"查找传送台UI时出错: {e.Message}");
            }
            return null;
        }
        #endregion

        #region 队友维护
        private void CheckAndMaintainTeammates()
        {
            if (!_teammateSpawnEnabled) return;

            CleanupDeadTeammates();
            _currentAliveCount = CountAliveTeammates();

            if (_currentAliveCount < _teammateCount && _isInRaid && !_isRespawning)
            {
                if (_totalSpawnedCount >= _maxTotalTeammates)
                {
                    Debug.Log($"已达到最大队友生成上限 {_maxTotalTeammates}，不再生成新队友");
                    return;
                }

                int neededCount = _teammateCount - _currentAliveCount;
                Debug.Log($"需要补充 {neededCount} 个队友，已生成: {_totalSpawnedCount}/{_maxTotalTeammates}");
                StartCoroutine(RespawnToMaintainCount(neededCount));
            }
        }

        private IEnumerator RespawnToMaintainCount(int neededCount)
        {
            _isRespawning = true;

            for (int i = 0; i < neededCount && _isInRaid; i++)
            {
                if (_totalSpawnedCount >= _maxTotalTeammates)
                {
                    Debug.Log("达到总生成上限，停止复活");
                    break;
                }

                yield return new WaitForSeconds(_respawnDelay);
                if (!_isInRaid) break;

                yield return StartCoroutine(SpawnSingleTeammate(_teammates.Count, true));
            }

            _isRespawning = false;
            _currentAliveCount = CountAliveTeammates();
            Debug.Log($"队友补充完成，当前存活: {_currentAliveCount}/{_teammateCount}，总生成: {_totalSpawnedCount}/{_maxTotalTeammates}");
        }

        // 修改：计算LittleBoss属性倍率 - 按照新要求调整
        private (float health, float damage, float speed) CalculateLittleBossMultipliers()
        {
            // 使用记录的参数
            int steps = _littleBossSteps;

            // 按照新要求调整倍率：每阶梯生命+0.1，攻击+0.05，移速+0.01
            float healthMultiplier = 1.0f + steps * 0.1f;
            float damageMultiplier = 1.0f + steps * 0.05f;
            float speedMultiplier = 1.0f + steps * 0.01f;

            // 移速最多加到2
            speedMultiplier = Mathf.Min(speedMultiplier, 2.0f);

            Debug.Log($"LittleBoss属性倍率计算: 参数{steps}, 血量倍率{healthMultiplier}, 伤害倍率{damageMultiplier}, 移速倍率{speedMultiplier}");

            return (healthMultiplier, damageMultiplier, speedMultiplier);
        }

        private IEnumerator SpawnSingleTeammate(int index, bool isRespawn)
        {
            if (!_teammateSpawnEnabled) yield break;

            if (!ArePrefabsReady())
            {
                yield return StartCoroutine(EnsurePrefabsInitialized());
                if (!ArePrefabsReady())
                {
                    Debug.LogError("生成队友失败：预制体未初始化");
                    yield break;
                }
            }

            Vector3 spawnPosition = FindValidSpawnPosition();
            if (spawnPosition == Vector3.zero)
            {
                Debug.LogWarning($"无法为队友 {index} 找到有效的生成位置");
                yield break;
            }

            AICharacterController ai = SpawnAIUsingEgg(spawnPosition);

            if (ai != null && SetupTeammate(ai))
            {
                if (IsInvalidAI(ai))
                {
                    Debug.LogWarning($"检测到无效AI: {ai.name}，立即删除");
                    UnityEngine.Object.Destroy(ai.gameObject);
                    yield break;
                }

                // 新增：为队友分配编号和名称（确保只分配一次）
                if (!_teammateNumbers.ContainsKey(ai))
                {
                    _teammateCounter++;
                    _teammateNumbers[ai] = _teammateCounter;

                    // 使用新的命名规则
                    string teammateName = GetTeammateDisplayName(ai);
                    Debug.Log($"为队友 {_teammateCounter} 分配名称: {teammateName}");
                }

                _teammates.Add(ai);
                _spawnedAIs.Add(ai);

                CharacterRandomPreset selectedPreset = GetCurrentPresetForAI(ai);
                bool isBoss = IsBossPreset(selectedPreset);

                // 新增：LittleBoss属性调整
                if (_enableMoneyCheck && _currentTeammateLevel == TeammateLevel.LittleBoss && GetCurrentPresetForAI(ai) == _littleBossPreset)
                {
                    var multipliers = CalculateLittleBossMultipliers();
                    EnemyStatModifier.ApplyEnemyMultipliers(ai.CharacterMainControl, multipliers.health, multipliers.damage, multipliers.speed);
                    Debug.Log($"已为LittleBoss队友应用属性调整: HP={multipliers.health:F1}x, DMG={multipliers.damage:F1}x, SPD={multipliers.speed:F1}x");
                }

                if (isBoss)
                {
                    _totalSpawnedCount += 5;
                    _bossTeammates[ai] = true;
                    Debug.Log($"生成Boss队友 {selectedPreset.name}，占用5个名额，总生成数: {_totalSpawnedCount}");
                    _respawnCounts[ai] = _maxRespawnCount;

                    // 对Boss队友进行特殊处理
                    ProcessBossTeammate(ai, selectedPreset);
                }
                else
                {
                    _totalSpawnedCount++;
                }

                // 新增：为队友分配编号和名称
                if (!_teammateNumbers.ContainsKey(ai))
                {
                    _teammateCounter++;
                    _teammateNumbers[ai] = _teammateCounter;
                }

                if (isRespawn)
                {
                    if (_respawnCounts.ContainsKey(ai))
                    {
                        _respawnCounts[ai]++;
                    }
                    else
                    {
                        _respawnCounts[ai] = 1;
                    }

                    string teammateType = isBoss ? "Boss队友" : "队友";
                    Debug.Log($"成功复活{teammateType} {index + 1}，复活次数: {_respawnCounts[ai]}/{_maxRespawnCount}");
                }
                else
                {
                    _respawnCounts[ai] = 0;
                    string teammateType = isBoss ? "Boss队友" : "队友";
                    Debug.Log($"成功生成初始{teammateType} {index + 1}");
                }

                Debug.Log($"总生成队友数: {_totalSpawnedCount}/{_maxTotalTeammates}");
            }

            yield return null;
        }

        // 新增：处理Boss队友的特殊问题
        private void ProcessBossTeammate(AICharacterController ai, CharacterRandomPreset preset)
        {
            if (ai == null) return;

            try
            {
                // 检查是否为有问题的Boss预设
                string presetName = preset.name;
                bool isProblematicBoss = false;

                foreach (string problematicName in _problematicBossPresets)
                {
                    if (presetName.Contains(problematicName))
                    {
                        isProblematicBoss = true;
                        break;
                    }
                }

                if (isProblematicBoss)
                {
                    Debug.Log($"检测到有问题的Boss预设: {presetName}，进行额外修复处理");

                    // 添加更积极的跟随行为
                    StartCoroutine(BossFollowRoutine(ai));
                }

                // 对所有Boss队友应用改进的AI行为
                ImproveBossAIBehavior(ai);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"处理Boss队友时出错: {ex.Message}");
            }
        }

        // 新增：改进Boss AI行为
        private void ImproveBossAIBehavior(AICharacterController ai)
        {
            if (ai == null) return;

            try
            {
                // 增加Boss队友的移动积极性
                NavMeshAgent navAgent = ai.GetComponent<NavMeshAgent>();
                if (navAgent != null)
                {
                    // 提高移动速度
                    navAgent.speed *= 1.2f;
                    // 减少发呆时间
                    navAgent.acceleration *= 1.5f;
                    // 更频繁的路径更新
                    navAgent.autoRepath = true;
                }

                // 设置更积极的跟随距离
                _followDistance = 15f; // Boss队友可以跟得更远一些
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"改进Boss AI行为时出错: {ex.Message}");
            }
        }

        // 新增：Boss队友专用跟随协程
        private IEnumerator BossFollowRoutine(AICharacterController ai)
        {
            if (ai == null) yield break;

            float lastFollowTime = 0f;
            float followInterval = 8f; // 每8秒检查一次跟随

            while (ai != null && !IsAIDead(ai) && _isInRaid)
            {
                if (Time.time - lastFollowTime >= followInterval)
                {
                    if (!_teammatesHalted)
                    {
                        Vector3 playerPosition = GetPlayerPosition();
                        if (playerPosition != Vector3.zero)
                        {
                            float distanceToPlayer = Vector3.Distance(ai.transform.position, playerPosition);

                            // 如果距离过远，强制重新计算跟随位置
                            if (distanceToPlayer > _positionAdjustThreshold * 1.5f)
                            {
                                Vector3 followPos = CalculateFollowPosition(ai);
                                ai.StopMove();
                                ai.MoveToPos(followPos);
                                Debug.Log($"强制Boss队友重新跟随，距离: {distanceToPlayer:F1}");
                            }
                        }
                    }
                    lastFollowTime = Time.time;
                }
                yield return new WaitForSeconds(2f);
            }
        }

        private bool IsInvalidAI(AICharacterController ai)
        {
            if (ai == null) return true;

            foreach (string invalidName in _invalidAIPrefabs)
            {
                if (ai.name.Contains(invalidName))
                {
                    return true;
                }
            }

            return false;
        }

        // 新增：检查是否为宠物AI（狗等）
        private bool IsPetAI(AICharacterController ai)
        {
            if (ai == null) return false;

            string aiName = ai.name.ToLower();

            // 检查预设名称是否包含宠物关键词
            foreach (string petKeyword in _excludedPetPresets)
            {
                if (aiName.Contains(petKeyword.ToLower()))
                {
                    Debug.Log($"检测到宠物AI并跳过: {ai.name}");
                    return true;
                }
            }

            return false;
        }

        // 新增：检查是否为玩家自带的狗
        private bool IsPlayerDog(AICharacterController ai)
        {
            if (ai == null) return false;

            // 检查是否是玩家自带的狗预设
            string aiName = ai.name.ToLower();
            if (aiName.Contains("petpreset_normalpet") || aiName.Contains("normalpet"))
            {
                Debug.Log($"检测到玩家自带狗: {ai.name}");
                return true;
            }

            return false;
        }

        private CharacterRandomPreset GetCurrentPresetForAI(AICharacterController ai)
        {
            return GetRandomPreset();
        }

        private Vector3 FindValidSpawnPosition()
        {
            Vector3 playerPosition = GetPlayerPosition();
            if (playerPosition == Vector3.zero) return Vector3.zero;

            for (int attempt = 0; attempt < _maxSpawnAttempts; attempt++)
            {
                Vector3 candidatePosition = CalculateCandidatePosition(playerPosition, attempt);

                if (IsPositionValid(candidatePosition, playerPosition))
                {
                    Debug.Log($"找到有效生成位置，尝试次数: {attempt + 1}");
                    return candidatePosition;
                }
            }

            Debug.LogWarning($"经过 {_maxSpawnAttempts} 次尝试后未找到有效生成位置，使用备用位置");
            return CalculateFallbackPosition(playerPosition);
        }

        private Vector3 CalculateCandidatePosition(Vector3 playerPos, int attempt)
        {
            float currentRadius = Mathf.Lerp(_minSpawnDistance, _spawnRadius, (float)attempt / _maxSpawnAttempts);

            float angle = UnityEngine.Random.Range(0f, 360f);
            float rad = angle * Mathf.Deg2Rad;

            float x = Mathf.Cos(rad) * currentRadius;
            float z = Mathf.Sin(rad) * currentRadius;

            Vector3 candidate = playerPos + new Vector3(x, 0f, z);

            candidate += new Vector3(
                UnityEngine.Random.Range(-1f, 1f),
                0f,
                UnityEngine.Random.Range(-1f, 1f)
            );

            return candidate;
        }

        private bool IsPositionValid(Vector3 position, Vector3 playerPosition)
        {
            if (!IsOnNavMesh(position)) return false;

            float distanceToPlayer = Vector3.Distance(position, playerPosition);
            if (distanceToPlayer < _minSpawnDistance) return false;

            if (HasCollisionAtPosition(position)) return false;

            if (!HasLineOfSight(playerPosition, position)) return false;

            return true;
        }

        private bool IsOnNavMesh(Vector3 position)
        {
            NavMeshHit hit;
            return NavMesh.SamplePosition(position, out hit, _navMeshCheckDistance, NavMesh.AllAreas);
        }

        private bool HasCollisionAtPosition(Vector3 position)
        {
            Collider[] colliders = Physics.OverlapSphere(position, 0.5f);
            foreach (Collider collider in colliders)
            {
                if (collider.CompareTag("Player") || collider.CompareTag("Teammate") || collider.isTrigger)
                    continue;

                return true;
            }
            return false;
        }

        private bool HasLineOfSight(Vector3 from, Vector3 to)
        {
            Vector3 direction = to - from;
            RaycastHit hit;

            if (Physics.Raycast(from, direction.normalized, out hit, direction.magnitude))
            {
                if (!hit.collider.CompareTag("Player") && !hit.collider.CompareTag("Teammate"))
                    return false;
            }
            return true;
        }

        private Vector3 CalculateFallbackPosition(Vector3 playerPos)
        {
            Vector3 behindPlayer = playerPos - (GetPlayerForward() * _minSpawnDistance);
            behindPlayer.y = playerPos.y;
            return behindPlayer;
        }

        private Vector3 GetPlayerForward()
        {
            CharacterMainControl player = _cachedPlayerControl ?? GetPlayerCharacterMainControl();
            return player != null ? player.transform.forward : Vector3.forward;
        }

        private AICharacterController SpawnAIUsingEgg(Vector3 position)
        {
            if (!ArePrefabsReady()) return null;

            CharacterMainControl player = _cachedPlayerControl ?? GetPlayerCharacterMainControl();
            if (player == null) return null;

            try
            {
                CharacterRandomPreset selectedPreset = GetRandomPreset();
                if (selectedPreset == null)
                {
                    Debug.LogError("无法获取预设");
                    return null;
                }

                Egg egg = UnityEngine.Object.Instantiate<Egg>(_eggPrefab, position, Quaternion.identity);
                Vector3 spawnDirection = player.transform.forward;
                egg.Init(position, spawnDirection * 1f, player, selectedPreset, 0.001f);

                Debug.Log($"使用预设生成敌人队友: {selectedPreset.name}");

                return FindNewAI(position, 15f);
            }
            catch (Exception ex)
            {
                Debug.LogError("生成AI时发生异常: " + ex.Message);
                return null;
            }
        }

        private AICharacterController FindNewAI(Vector3 spawnPosition, float maxDistance)
        {
            AICharacterController[] allAIs = UnityEngine.Object.FindObjectsOfType<AICharacterController>();
            AICharacterController closestAI = null;
            float closestDistance = float.MaxValue;

            foreach (AICharacterController ai in allAIs)
            {
                if (ai == null || _spawnedAIs.Contains(ai) || IsPetAI(ai)) continue; // 新增：跳过宠物AI

                // 新增：如果狗功能关闭，跳过玩家自带的狗
                if (!_enableDogFunction && IsPlayerDog(ai))
                {
                    Debug.Log($"狗功能已关闭，跳过玩家自带狗: {ai.name}");
                    continue;
                }

                float distance = Vector3.Distance(ai.transform.position, spawnPosition);
                if (distance < closestDistance && distance < maxDistance)
                {
                    closestDistance = distance;
                    closestAI = ai;
                }
            }
            return closestAI;
        }

        private bool SetupTeammate(AICharacterController ai)
        {
            if (ai == null) return false;

            // 新增：检查是否为宠物AI，如果是则跳过设置
            if (IsPetAI(ai))
            {
                Debug.Log($"跳过宠物AI设置: {ai.name}");
                return false;
            }

            // 新增：如果狗功能关闭，跳过玩家自带的狗
            if (!_enableDogFunction && IsPlayerDog(ai))
            {
                Debug.Log($"狗功能已关闭，跳过玩家自带狗设置: {ai.name}");
                return false;
            }

            try
            {
                CharacterMainControl player = _cachedPlayerControl ?? GetPlayerCharacterMainControl();
                if (player != null)
                {
                    ai.leader = player;

                    // 配置NavMeshAgent以减少自动行为干扰
                    NavMeshAgent navAgent = ai.GetComponent<NavMeshAgent>();
                    if (navAgent != null)
                    {
                        navAgent.autoRepath = false; // 禁用自动重新寻路
                        navAgent.autoBraking = true; // 保持自动刹车
                        navAgent.stoppingDistance = 1f; // 设置停止距离
                    }

                    Vector3 followPosition = CalculateFollowPosition(ai);

                    if (_teammatesHalted)
                    {
                        ai.StopMove();
                    }
                    else
                    {
                        ai.StopMove();
                        ai.MoveToPos(followPosition);
                    }

                    // 初始化手动移动状态
                    _manualMoveInProgress[ai] = false;
                    _manualMoveEndTime[ai] = 0f;

                    // 初始化当前指令
                    _currentCommands[ai] = "跟随";

                    return true;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError("设置AI时出错: " + ex.Message);
            }
            return false;
        }

        private Vector3 CalculateFollowPosition(AICharacterController ai)
        {
            Vector3 playerPosition = GetPlayerPosition();
            if (playerPosition == Vector3.zero) return playerPosition;

            if (_assignedPositions.ContainsKey(ai))
            {
                Vector3 assignedPos = _assignedPositions[ai];
                if (Vector3.Distance(assignedPos, playerPosition) < _positionAdjustThreshold &&
                    IsPositionValidForTeammate(assignedPos, ai))
                {
                    return assignedPos;
                }
            }

            Vector3 newPosition = FindValidTeammatePosition(ai, playerPosition);
            _assignedPositions[ai] = newPosition;
            return newPosition;
        }

        private Vector3 FindValidTeammatePosition(AICharacterController ai, Vector3 playerPosition)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                float angle = UnityEngine.Random.Range(0f, 360f);
                float distance = UnityEngine.Random.Range(_minTeammateDistance, _followDistance);

                Vector3 candidate = playerPosition +
                    Quaternion.Euler(0, angle, 0) * Vector3.forward * distance;

                if (IsPositionValidForTeammate(candidate, ai))
                {
                    return candidate;
                }
            }

            Vector3 behindPlayer = playerPosition - (GetPlayerForward() * _minTeammateDistance);
            return behindPlayer;
        }

        private bool IsPositionValidForTeammate(Vector3 position, AICharacterController excludeAI)
        {
            if (!IsOnNavMesh(position)) return false;

            foreach (var teammate in _teammates)
            {
                if (teammate != null && teammate != excludeAI && !IsAIDead(teammate))
                {
                    float distance = Vector3.Distance(position, teammate.transform.position);
                    if (distance < _minTeammateDistance)
                    {
                        return false;
                    }
                }
            }

            return true;
        }
        #endregion

        #region MOD控制功能 - 修复贪吃的狗控制问题
        // 修改：所有队友前往指定位置 - 排除贪吃的狗
        private void TeammateGotoHereImproved(Vector3 position, float waitTime)
        {
            if (_teammates.Count == 0) return;

            // 新增：设置跟随阻断计时器
            TeammateFollowBlockTimer = waitTime;

            foreach (AICharacterController ai in _teammates)
            {
                // 新增：跳过贪吃的狗
                if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                {
                    Debug.Log("跳过贪吃的狗，不执行移动命令");
                    continue;
                }

                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    // 停止当前移动
                    ai.StopMove();

                    // 禁用NavMeshAgent的自动行为
                    NavMeshAgent navAgent = ai.GetComponent<NavMeshAgent>();
                    if (navAgent != null)
                    {
                        navAgent.autoRepath = false;
                        navAgent.isStopped = false; // 确保不被停止
                    }

                    // 直接移动到目标位置，不经过跟随逻辑
                    Vector3 targetPos = position + new Vector3(UnityEngine.Random.Range(-3f, 3f), 0f, UnityEngine.Random.Range(-3f, 3f));

                    // 使用NavMesh确保位置有效
                    NavMeshHit hit;
                    if (NavMesh.SamplePosition(targetPos, out hit, 10f, NavMesh.AllAreas))
                    {
                        // 设置手动移动状态
                        _manualMoveInProgress[ai] = true;
                        _manualMoveEndTime[ai] = Time.time + _manualMoveDuration;

                        // 强制移动到目标位置
                        ai.MoveToPos(hit.position);

                        // 对于有NavMeshAgent的AI，也直接设置目的地
                        if (navAgent != null)
                        {
                            navAgent.SetDestination(hit.position);
                            navAgent.isStopped = false;
                        }

                        // 更新指令状态
                        _currentCommands[ai] = "移动";

                        Debug.Log($"队友强制前往位置: {hit.position}, 距离玩家: {Vector3.Distance(GetPlayerPosition(), hit.position):F1}米");
                    }
                    else
                    {
                        // 如果NavMesh位置无效，使用原始位置
                        _manualMoveInProgress[ai] = true;
                        _manualMoveEndTime[ai] = Time.time + _manualMoveDuration;
                        ai.MoveToPos(targetPos);

                        if (navAgent != null)
                        {
                            navAgent.SetDestination(targetPos);
                            navAgent.isStopped = false;
                        }

                        // 更新指令状态
                        _currentCommands[ai] = "移动";
                    }
                }
            }

            // 显示文本
            ShowTeammateActionTexts(_coverTexts);

            Debug.Log($"所有队友已强制前往指定位置（排除贪吃的狗），手动移动模式持续{_manualMoveDuration}秒，跟随阻断{waitTime}秒");
        }

        // 修改：只摸物资，不包含打药功能
        private void RandomTeammateSearchAndPickup()
        {
            if (_teammates.Count == 0) return;

            List<AICharacterController> aliveTeammates = new List<AICharacterController>();
            foreach (AICharacterController ai in _teammates)
            {
                // 新增：排除贪吃的狗
                if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                {
                    continue;
                }

                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    aliveTeammates.Add(ai);
                }
            }

            if (aliveTeammates.Count == 0) return;

            // 随机选择一个队友执行舔包操作
            AICharacterController randomAI = aliveTeammates[UnityEngine.Random.Range(0, aliveTeammates.Count)];

            // 检查是否为贪吃的狗，使用不同的搜索方法
            if (randomAI == _greedyRatTeammate || (randomAI.GetComponent<RatMarkerComponent>() != null && randomAI.GetComponent<RatMarkerComponent>().isGreedyRat))
            {
                SearchAndPickupForRat(randomAI);
            }
            else
            {
                SearchAndPickupNormal(randomAI);
            }

            randomAI.CharacterMainControl.SwitchToFirstAvailableWeapon();

            // 更新指令状态
            _currentCommands[randomAI] = "舔包";

            // 使用新的文本弹出逻辑 - 单个队友100%弹出
            ShowSingleTeammateText(randomAI, _pickupTexts);
        }

        // 新增：普通队友搜索拾取方法（5米范围）
        private void SearchAndPickupNormal(AICharacterController ai)
        {
            float searchRadius = 5f;

            Collider[] colliders = new Collider[99999];
            int num = Physics.OverlapSphereNonAlloc(ai.CharacterMainControl.transform.position, searchRadius, colliders);

            for (int i = 0; i < num; i++)
            {
                try
                {
                    Collider collider = colliders[i];

                    // 检查战利品箱
                    var lootbox = collider.GetComponent<InteractableLootbox>();
                    if (lootbox != null && lootbox.Inventory != null && lootbox.Inventory.Content != null && lootbox.Inventory.Content.Count > 0)
                    {
                        List<Item> valuableItems = new List<Item>();
                        foreach (Item item in lootbox.Inventory.Content)
                        {
                            if (item.GetTotalRawValue() >= 0) // 可以根据需要调整价值阈值
                            {
                                valuableItems.Add(item);
                            }
                        }

                        for (int j = valuableItems.Count - 1; j >= 0; j--)
                        {
                            Item item = valuableItems[j];
                            try
                            {
                                if (ai.CharacterMainControl.CharacterItem.Inventory.GetFirstEmptyPosition(0) >= 0 &&
                                    ai.CharacterMainControl.PickupItem(item))
                                {
                                    // 使用辅助方法标记物品
                                    MarkItemAsAIPicked(item);
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                    else
                    {
                        // 检查可拾取物品
                        var pickup = collider.GetComponent<InteractablePickup>();
                        if (pickup != null && pickup.ItemAgent != null && pickup.ItemAgent.Item != null)
                        {
                            try
                            {
                                Item item = pickup.ItemAgent.Item;
                                if (ai.CharacterMainControl.CharacterItem.Inventory.GetFirstEmptyPosition(0) >= 0 &&
                                    item.GetTotalRawValue() >= 0 &&
                                    ai.CharacterMainControl.PickupItem(item))
                                {
                                    // 使用辅助方法标记物品
                                    MarkItemAsAIPicked(item);
                                }
                            }
                            catch (Exception) { }
                        }
                    }
                }
                catch (Exception) { }
            }
        }

        // 修改：新增所有队友打药功能 - 排除贪吃的狗
        private void AllTeammateHeal()
        {
            if (_teammates.Count == 0) return;

            bool hasHealingTeammate = false;

            // 遍历所有队友执行打药
            foreach (AICharacterController ai in _teammates)
            {
                // 跳过贪吃的狗
                if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                {
                    continue;
                }

                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    if (HealSelf(ai))
                    {
                        hasHealingTeammate = true;
                        // 更新指令状态
                        _currentCommands[ai] = "打药";
                    }
                }
            }

            if (hasHealingTeammate)
            {
                // 使用新的文本弹出逻辑
                ShowTeammateActionTexts(_healTexts);
            }
        }

        // 治疗自身
        private bool HealSelf(AICharacterController ai)
        {
            if (ai.CharacterMainControl.Health.CurrentHealth / ai.CharacterMainControl.Health.MaxHealth <= 0.9f)
            {
                foreach (var item in ai.CharacterMainControl.CharacterItem.Inventory)
                {
                    if (item.TypeID == 10 || item.TypeID == 20 || item.TypeID == 15 || item.TypeID == 16 || item.TypeID == 17)
                    {
                        ai.CharacterMainControl.UseItem(item);
                        return true;
                    }
                }
                return false;
            }
            return false;
        }

        // 辅助方法：标记物品为AI拾取
        private void MarkItemAsAIPicked(Item item)
        {
            if (!_aiPickedItems.Contains(item))
            {
                _aiPickedItems.Add(item);
            }
        }

        // 辅助方法：检查物品是否被AI拾取
        private bool IsItemAIPicked(Item item)
        {
            return _aiPickedItems.Contains(item);
        }

        // 辅助方法：移除物品的AI拾取标记
        private void RemoveAIPickedMark(Item item)
        {
            _aiPickedItems.Remove(item);
        }

        // 修改：丢弃物品功能 - 重命名为DropItemForAll以避免冲突
        private void DropItemForAll()
        {
            if (_teammates.Count == 0) return;

            bool hasDroppingTeammate = false;
            bool hasRatDropped = false;

            foreach (AICharacterController ai in _teammates)
            {
                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    // 检查是否为贪吃的狗
                    if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                    {
                        // 特殊处理贪吃的狗
                        if (HandleRatItemDrop(ai))
                        {
                            hasRatDropped = true;
                            // 注意：贪吃的狗的特殊文本已经在HandleRatItemDrop中显示，这里不再重复显示
                        }
                    }
                    else
                    {
                        // 普通队友正常处理
                        DropSingleItem(ai);
                        hasDroppingTeammate = true;
                        // 更新指令状态
                        _currentCommands[ai] = "共享";
                    }
                }
            }

            // 只有普通队友才显示普通文本
            if (hasDroppingTeammate && !hasRatDropped)
            {
                ShowTeammateActionTexts(_dropItemTexts);
            }
            else if (hasRatDropped)
            {
                Debug.Log("贪吃的狗已处理物资上交，使用专属文本");
                // 贪吃的狗的文本已经在HandleRatItemDrop中显示，这里不需要再显示
            }
        }

        // 修改：单个AI丢弃物品 - 重命名为DropSingleItem以避免冲突
        private void DropSingleItem(AICharacterController ai)
        {
            List<Item> itemsToDrop = new List<Item>();
            foreach (Item item in ai.CharacterMainControl.CharacterItem.Inventory)
            {
                if (IsItemAIPicked(item))
                {
                    itemsToDrop.Add(item);
                }
            }

            if (itemsToDrop.Count == 0) return;

            // 创建战利品箱
            var lootbox = CreateLootbox(ai);

            foreach (Item item in itemsToDrop)
            {
                RemoveAIPickedMark(item);
                lootbox.Inventory.AddAndMerge(item, 0);
            }

            lootbox.Inventory.Sort();
        }

        // 创建战利品箱
        private InteractableLootbox CreateLootbox(AICharacterController ai)
        {
            var lootbox = UnityEngine.Object.Instantiate<InteractableLootbox>(
                ai.CharacterMainControl.deadLootBoxPrefab,
                ai.CharacterMainControl.transform.position,
                ai.CharacterMainControl.transform.rotation);

            MultiSceneCore.MoveToActiveWithScene(lootbox.gameObject, SceneManager.GetActiveScene().buildIndex);

            // 直接使用 lootbox 已有的 Inventory，不重新赋值
            if (lootbox.Inventory != null)
            {
                lootbox.Inventory.SetCapacity(512);
            }

            return lootbox;
        }

        // 全体换弹 - 排除贪吃的狗
        private void AllReload()
        {
            if (_teammates.Count == 0) return;

            bool hasReloadingTeammate = false;

            foreach (AICharacterController ai in _teammates)
            {
                // 跳过贪吃的狗
                if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                {
                    continue;
                }

                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    if (ai.CharacterMainControl.TryToReload(null))
                    {
                        hasReloadingTeammate = true;
                        // 更新指令状态
                        _currentCommands[ai] = "换弹";
                    }
                }
            }

            if (hasReloadingTeammate)
            {
                // 使用新的文本弹出逻辑
                ShowTeammateActionTexts(_reloadTexts);
            }
        }

        // 新增：改进的文本弹出逻辑 - 确保至少一个队友100%弹出文本，其他队友50%概率
        private void ShowTeammateActionTexts(List<string> textList)
        {
            if (_teammates.Count == 0 || textList.Count == 0) return;

            List<AICharacterController> aliveTeammates = new List<AICharacterController>();
            foreach (AICharacterController ai in _teammates)
            {
                // 跳过贪吃的狗
                if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                {
                    continue;
                }

                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    aliveTeammates.Add(ai);
                }
            }

            if (aliveTeammates.Count == 0) return;

            // 重置保证文本标志
            _hasGuaranteedTextShown = false;

            foreach (AICharacterController ai in aliveTeammates)
            {
                // 第一个队友100%弹出文本，其他队友50%概率弹出
                if (!_hasGuaranteedTextShown || UnityEngine.Random.Range(0f, 1f) < 0.5f)
                {
                    string randomText = textList[UnityEngine.Random.Range(0, textList.Count)];
                    ai.CharacterMainControl.PopText(randomText, -1f);

                    if (!_hasGuaranteedTextShown)
                    {
                        _hasGuaranteedTextShown = true; // 确保至少有一个文本弹出
                    }
                }
            }
        }

        // 新增：单个队友文本显示（100%弹出）
        private void ShowSingleTeammateText(AICharacterController ai, List<string> textList)
        {
            if (ai != null && !IsAIDead(ai) && textList.Count > 0 && !IsPetAI(ai))
            {
                string randomText = textList[UnityEngine.Random.Range(0, textList.Count)];
                ai.CharacterMainControl.PopText(randomText, -1f);
            }
        }

        // 获取地面位置（狗标指向）- 修复InputSystem问题
        private Vector3 GetGroundPosition()
        {
            try
            {
                // 使用传统的Input系统而不是InputSystem
                Vector3 mousePos = Input.mousePosition;
                Ray ray = LevelManager.Instance.GameCamera.renderCamera.ScreenPointToRay(mousePos);
                LayerMask mask = GameplayDataSettings.Layers.wallLayerMask | GameplayDataSettings.Layers.groundLayerMask;
                RaycastHit hit;

                if (Physics.Raycast(ray, out hit, 100f, mask, QueryTriggerInteraction.Ignore))
                {
                    return hit.point;
                }
            }
            catch (Exception) { }

            return GetPlayerPosition();
        }
        #endregion

        #region 跟随阻断修复 - 新增Harmony补丁
        // 新增：Harmony补丁类，用于阻断队友的自动跟踪行为
        [HarmonyPatch]
        public class TeammateFollowBlockPatches
        {
            // 补丁TraceTarget的OnUpdate方法
            [HarmonyPatch(typeof(TraceTarget), "OnUpdate")]
            [HarmonyPrefix]
            private static bool TraceTargetOnUpdatePrefix(TraceTarget __instance)
            {
                return !ShouldBlockTeammateFollow(__instance.agent);
            }

            // 补丁TraceTarget的OnExecute方法
            [HarmonyPatch(typeof(TraceTarget), "OnExecute")]
            [HarmonyPrefix]
            private static bool TraceTargetOnExecutePrefix(TraceTarget __instance)
            {
                return !ShouldBlockTeammateFollow(__instance.agent);
            }

            // 补丁TraceTarget的OnStop方法
            [HarmonyPatch(typeof(TraceTarget), "OnStop")]
            [HarmonyPrefix]
            private static bool TraceTargetOnStopPrefix(TraceTarget __instance)
            {
                return !ShouldBlockTeammateFollow(__instance.agent);
            }

            // 补丁StopMoving的OnExecute方法
            [HarmonyPatch(typeof(StopMoving), "OnExecute")]
            [HarmonyPrefix]
            private static bool StopMovingOnExecutePrefix(StopMoving __instance)
            {
                return !ShouldBlockTeammateFollow(__instance.agent);
            }

            // 判断是否应该阻断队友跟随
            private static bool ShouldBlockTeammateFollow(AICharacterController ai)
            {
                try
                {
                    // 如果计时器还在运行，阻断跟随行为
                    if (ModBehaviour.TeammateFollowBlockTimer >= 0f)
                    {
                        // 检查这个AI是否是我们生成的队友
                        if (ai != null && ai.leader != null && ai.leader.IsMainCharacter)
                        {
                            Debug.Log($"阻断队友自动跟随行为，剩余阻断时间: {ModBehaviour.TeammateFollowBlockTimer:F1}秒");
                            return true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"检查队友跟随阻断时出错: {ex.Message}");
                }
                return false;
            }
        }

        // 新增：贪吃的狗名称替换Harmony补丁
        [HarmonyPatch(typeof(HealthBar), "LateUpdate")]
        public class ChangeTeammateNameColor
        {
            [HarmonyPrefix]
            private static void Prefix(HealthBar __instance, TextMeshProUGUI ___nameText)
            {
                // 检测是否是队友（同队伍且不是玩家自己）
                if (__instance.target.team == LevelManager.Instance.MainCharacter.Team &&
                    !__instance.target.TryGetCharacter().IsMainCharacter)
                {
                    // 检查是否有贪吃的狗标记
                    var ratMarker = __instance.target.GetComponent<RatMarkerComponent>();
                    if (ratMarker != null && ratMarker.isGreedyRat)
                    {
                        // 设置队友名称为"贪吃的狗"
                        ___nameText.text = "贪吃的狗";
                    }
                }
            }
        }
        #endregion

        #region 队友状态HUD系统
        // 新增：绘制队友状态HUD - 尺寸增大为原来的两倍
        private void DrawTeammateHUD()
        {
            if (!_showTeammateHUD || !_isInRaid || _teammates.Count == 0 || !_guiStylesInitialized) return;

            // 修改：计算HUD位置 - 移动到右侧操作说明下方，尺寸缩小到3/5
            float hudWidth = 560f * 0.6f; // 缩小到3/5
            float hudHeight = Mathf.Min(800f * 0.6f, 160f * 0.6f + (_teammates.Count * 150f * 0.6f)); // 动态高度，缩小到3/5
            float hudX = Screen.width - hudWidth - 20f; // 屏幕右侧
            float hudY = 180f; // 在F2菜单基本说明文字下方一点点

            // 绘制HUD背景
            GUI.Box(new Rect(hudX, hudY, hudWidth, hudHeight), "", _hudBackgroundStyle);

            // 绘制标题
            GUI.Label(new Rect(hudX + 12f, hudY + 12f, hudWidth - 24f, 30f), "队友状态", _headerLabelStyle);

            // 绘制队友状态卡片
            float currentY = hudY + 54f; // 缩小间距
            int aliveCount = 0;

            foreach (var teammate in _teammates)
            {
                if (teammate != null && !IsAIDead(teammate))
                {
                    DrawTeammateStatusCard(teammate, hudX + 12f, currentY, hudWidth - 24f, 84f); // 卡片高度缩小到3/5
                    currentY += 90f; // 间距缩小到3/5
                    aliveCount++;
                }
            }
            // 如果没有存活的队友，显示提示
            if (aliveCount == 0)
            {
                GUI.Label(new Rect(hudX + 12f, hudY + 54f, hudWidth - 24f, 36f), "暂无存活的队友", _hudStatusStyle);
            }

            // 绘制HUD底部状态栏
            string hudStatus = $"F4切换显示 | 存活: {aliveCount}/{_teammates.Count}";
            GUI.Label(new Rect(hudX + 12f, hudY + hudHeight - 30f, hudWidth - 24f, 24f), hudStatus, _hudStatusStyle);
        }

        // 修改绘制单个队友状态卡片方法，缩小尺寸到3/5
        private void DrawTeammateStatusCard(AICharacterController teammate, float x, float y, float width, float height)
        {
            if (teammate == null || IsAIDead(teammate)) return;

            try
            {
                // 绘制卡片背景
                GUI.Box(new Rect(x, y, width, height), "", _hudTeammateCardStyle);

                float currentX = x + 10f; // 缩小内边距
                float currentY = y + 10f;
                float contentWidth = width - 20f;

                // 获取队友信息
                string teammateName = GetTeammateDisplayName(teammate);
                float healthPercent = GetTeammateHealthPercent(teammate);
                float distance = Vector3.Distance(GetPlayerPosition(), teammate.transform.position);

                // 绘制队友名称
                GUI.Label(new Rect(currentX, currentY, contentWidth * 0.7f, 22f), teammateName, _hudNameStyle);

                // 绘制距离
                string distanceText = $"{distance:F1}m";
                GUI.Label(new Rect(currentX + contentWidth * 0.7f, currentY, contentWidth * 0.3f, 22f), distanceText, _hudDistanceStyle);

                currentY += 24f;

                // 绘制血条背景 - 尺寸缩小
                float healthBarWidth = contentWidth - 72f; // 缩小血条宽度
                GUI.Box(new Rect(currentX, currentY, healthBarWidth, 14f), "", _hudHealthBarBackgroundStyle); // 缩小血条高度

                // 根据血量设置血条颜色
                Color healthColor = healthPercent > 0.6f ? new Color(0.2f, 0.8f, 0.2f, 0.9f) :
                                  healthPercent > 0.3f ? new Color(1f, 0.8f, 0.2f, 0.9f) :
                                  new Color(0.8f, 0.2f, 0.2f, 0.9f);

                _hudHealthBarForegroundStyle.normal.background = CreateTexture(2, 2, healthColor);

                // 绘制血条前景
                GUI.Box(new Rect(currentX, currentY, healthBarWidth * healthPercent, 14f), "", _hudHealthBarForegroundStyle);

                // 绘制血量文本
                string healthText = $"{healthPercent * 100:F0}%";
                GUI.Label(new Rect(currentX + healthBarWidth + 6f, currentY, 66f, 14f), healthText, _hudHealthStyle);

                currentY += 18f;

                // 绘制当前指令
                string command = GetCurrentCommand(teammate);
                GUI.Label(new Rect(currentX + contentWidth * 0.6f, currentY, contentWidth * 0.4f, 19f), command, _hudStatusStyle);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"绘制队友状态卡片时出错: {ex.Message}");
            }
        }

        // 修改：获取队友显示名称 - 修复第一个队友名称问题
        private string GetTeammateDisplayName(AICharacterController teammate)
        {
            // 首先检查是否是贪吃的狗
            if (teammate == _greedyRatTeammate || (teammate.GetComponent<RatMarkerComponent>() != null && teammate.GetComponent<RatMarkerComponent>().isGreedyRat))
            {
                return "狗狗";
            }

            // 获取队友编号
            int number = GetTeammateNumber(teammate);

            // 新增：如果狗功能关闭，第一个队友正常显示为鸭鸭I
            if (!_enableDogFunction && number == 1)
            {
                string romanNumeral1 = ConvertToRoman(number);
                return $"{_normalTeammatePrefix}{romanNumeral1}";
            }

            // 第一个队友（编号1）显示为"狗狗"（仅在狗功能开启时）
            if (_enableDogFunction && number == 1)
            {
                return "狗狗";
            }

            // 将数字编号转换为罗马数字（从1开始）
            string romanNumeral = ConvertToRoman(number);

            // 检查是否开启了花钱买队友功能
            if (_enableMoneyCheck)
            {
                // 根据队友等级显示不同的名称
                TeammateLevel level = GetTeammateLevel(teammate);

                switch (level)
                {
                    case TeammateLevel.LittleBoss:
                        return $"{_littleBossTeammatePrefix}{romanNumeral}"; // 使用罗马数字
                    case TeammateLevel.Boss:
                        return $"{_bossTeammatePrefix}{romanNumeral}"; // 使用罗马数字
                    case TeammateLevel.Raider:
                        return $"{_raiderTeammatePrefix}{romanNumeral}"; // 使用罗马数字
                    case TeammateLevel.USEC:
                        return $"{_usecTeammatePrefix}{romanNumeral}"; // 使用罗马数字
                    case TeammateLevel.Scav:
                    default:
                        return $"{_normalTeammatePrefix}{romanNumeral}"; // 使用罗马数字
                }
            }
            else
            {
                // 没有开启花钱买队友功能，显示鸭鸭I、鸭鸭II...
                return $"{_normalTeammatePrefix}{romanNumeral}"; // 使用罗马数字
            }
        }

        // 新增：将数字转换为罗马数字的方法
        private string ConvertToRoman(int number)
        {
            if (number < 1 || number > 20)
                return number.ToString(); // 超出范围使用阿拉伯数字

            string[] romanNumerals = {
        "I", "II", "III", "IV", "V",
        "VI", "VII", "VIII", "IX", "X",
        "XI", "XII", "XIII", "XIV", "XV",
        "XVI", "XVII", "XVIII", "XIX", "XX"
    };

            return romanNumerals[number - 1];
        }

        // 新增：获取队友等级
        private TeammateLevel GetTeammateLevel(AICharacterController teammate)
        {
            // 这里需要根据队友的预设来判断等级
            // 由于代码中没有直接保存每个队友的等级，我们需要根据预设名称来判断
            string presetName = GetShortPresetName(teammate.name).ToLower();

            if (presetName.Contains("littleboss"))
                return TeammateLevel.LittleBoss;
            else if (presetName.Contains("boss") || presetName.Contains("miniboss"))
                return TeammateLevel.Boss;
            else if (presetName.Contains("raider") || presetName.Contains("rogue"))
                return TeammateLevel.Raider;
            else if (presetName.Contains("usec") || presetName.Contains("bear") || presetName.Contains("pmc"))
                return TeammateLevel.USEC;
            else
                return TeammateLevel.Scav;
        }

        // 新增：获取队友编号
        private int GetTeammateNumber(AICharacterController teammate)
        {
            if (_teammateNumbers.ContainsKey(teammate))
            {
                return _teammateNumbers[teammate];
            }
            return 0;
        }

        // 新增：获取队友当前指令
        private string GetCurrentCommand(AICharacterController teammate)
        {
            if (_currentCommands.ContainsKey(teammate))
            {
                return _currentCommands[teammate];
            }
            return "跟随";
        }

        // 新增：获取队友血量百分比
        private float GetTeammateHealthPercent(AICharacterController teammate)
        {
            try
            {
                if (teammate?.CharacterMainControl?.Health != null)
                {
                    return teammate.CharacterMainControl.Health.CurrentHealth / teammate.CharacterMainControl.Health.MaxHealth;
                }
            }
            catch { }
            return 0f;
        }

        #endregion

        #region 传送台菜单系统 - 添加狗功能开关
        private void DrawTeammateMenu()
        {
            if (!_showTeammateMenu || !_guiStylesInitialized) return;

            // 修改：增大传送台菜单尺寸，确保按钮完整显示
            float menuWidth = 350f;
            float menuHeight = 480f; // 增加高度以容纳新按钮
            float menuX = _f2MenuRect.x;
            float menuY = _f2MenuRect.y + _f2MenuRect.height + 20f;

            // 修改：使用半透明淡蓝色背景
            GUIStyle backgroundStyle = new GUIStyle(GUI.skin.box);
            backgroundStyle.normal.background = CreateTexture(2, 2, new Color(0.3f, 0.5f, 0.8f, 0.85f));

            GUI.Box(new Rect(menuX, menuY, menuWidth, menuHeight), "", backgroundStyle);

            // 修改：调整内部区域大小以适应更大的菜单，并确保居中布局
            GUILayout.BeginArea(new Rect(menuX + 10f, menuY + 10f, menuWidth - 20f, menuHeight - 20f));

            // 标题 - 居中显示
            GUIStyle titleStyle = new GUIStyle(GUI.skin.label);
            titleStyle.normal.textColor = Color.white;
            titleStyle.fontSize = 18;
            titleStyle.fontStyle = FontStyle.Bold;
            titleStyle.alignment = TextAnchor.MiddleCenter;

            GUILayout.Label("队友设置", titleStyle);
            GUILayout.Space(12f);

            // 创建一个垂直区域来居中所有按钮
            GUILayout.BeginVertical();
            GUILayout.FlexibleSpace(); // 顶部弹性空间

            // 修改：使用新的居中按钮绘制方法
            float buttonWidth = menuWidth - 40f;
            float buttonHeight = 50f;

            // 匹配队友按钮 - 带状态显示
            string matchTeammateText = _teammateSpawnEnabled ? "匹配队友 (✅已启用)" : "匹配队友 (❌已禁用)";
            DrawCenteredTeleportButton(matchTeammateText, _teammateSpawnEnabled,
                () => ToggleTeammateSpawn(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // 组排模式按钮 - 带状态显示
            string squadModeText = _squadMode ? "组排模式 (✅已启用)" : "组排模式 (❌已禁用)";
            DrawCenteredTeleportButton(squadModeText, _squadMode,
                () => ToggleSquadMode(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // Boss队友开关按钮
            string bossTeammateText = _allowBossTeammates ? "Boss队友 (✅已启用)" : "Boss队友 (❌已禁用)";
            DrawCenteredTeleportButton(bossTeammateText, _allowBossTeammates,
                () => ToggleBossTeammates(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // 仅匹配鸭鸭队友按钮
            string normalTeammateText = _onlyNormalTeammates ? "仅匹配\"鸭鸭\"队友 (✅已启用)" : "仅匹配\"鸭鸭\"队友 (❌已禁用)";
            DrawCenteredTeleportButton(normalTeammateText, _onlyNormalTeammates,
                () => ToggleOnlyNormalTeammates(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // 鸭币检测队友等级按钮
            string moneyCheckText = _enableMoneyCheck ? "\"pay to win！ (✅已启用)" : "pay to win！ (❌已禁用)";
            DrawCenteredTeleportButton(moneyCheckText, _enableMoneyCheck,
                () => ToggleMoneyCheck(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // 新增：贪吃的狗特殊队友按钮
            string greedyRatText = _enableGreedyRat ? "贪吃的狗 (✅已启用)" : "贪吃的狗 (❌已禁用)";
            DrawCenteredTeleportButton(greedyRatText, _enableGreedyRat,
                () => ToggleGreedyRat(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // 新增：狗功能开关按钮
            string dogFunctionText = _enableDogFunction ? "狗功能 (✅已启用)" : "狗功能 (❌已禁用)";
            DrawCenteredTeleportButton(dogFunctionText, _enableDogFunction,
                () => ToggleDogFunction(), buttonWidth, buttonHeight);

            GUILayout.Space(8f);

            // 新增：队友状态HUD开关按钮
            string hudText = _showTeammateHUD ? "队友状态HUD (✅已启用)" : "队友状态HUD (❌已禁用)";
            DrawCenteredTeleportButton(hudText, _showTeammateHUD,
                () => ToggleTeammateHUD(), buttonWidth, buttonHeight);

            GUILayout.FlexibleSpace(); // 底部弹性空间
            GUILayout.EndVertical();

            GUILayout.EndArea();
        }

        /// <summary>
        /// 新增：绘制居中的传送台按钮
        /// </summary>
        private void DrawCenteredTeleportButton(string buttonText, bool isActive, Action onClick, float width, float height)
        {
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace(); // 左侧弹性空间

            GUIStyle buttonStyle = isActive ? _teleportButtonActiveStyle : _teleportButtonStyle;

            // 创建临时样式确保文本居中
            GUIStyle centeredButtonStyle = new GUIStyle(buttonStyle);
            centeredButtonStyle.alignment = TextAnchor.MiddleCenter;
            centeredButtonStyle.fixedWidth = width;
            centeredButtonStyle.fixedHeight = height;
            centeredButtonStyle.fontSize = 14; // 调整字体大小确保文本完整显示

            if (GUILayout.Button(buttonText, centeredButtonStyle, GUILayout.Width(width), GUILayout.Height(height)))
            {
                onClick?.Invoke();
            }

            GUILayout.FlexibleSpace(); // 右侧弹性空间
            GUILayout.EndHorizontal();
        }

        /// <summary>
        /// 使用时间间隔控制的位置检测
        /// </summary>
        private void PerformPositionChecksWithInterval()
        {
            float currentTime = Time.time;
            if (currentTime - _lastPositionCheckTime >= _positionCheckInterval)
            {
                if (!_teammatesHalted)
                {
                    HandleTeammateFollow();
                }
                _lastPositionCheckTime = currentTime;
            }
        }

        /// <summary>
        /// 绘制传送台按钮 - 匹配难度MOD风格
        /// </summary>
        private void DrawTeleportButton(string buttonText, bool isActive, Action onClick)
        {
            GUIStyle buttonStyle = isActive ? _teleportButtonActiveStyle : _teleportButtonStyle;

            if (GUILayout.Button(buttonText, buttonStyle, GUILayout.Height(45f))) // 调整高度以适应更多按钮
            {
                onClick?.Invoke();
            }
        }

        /// <summary>
        /// 切换队友生成状态
        /// </summary>
        private void ToggleTeammateSpawn()
        {
            _teammateSpawnEnabled = !_teammateSpawnEnabled;
            OnTeammateToggleChanged();
        }

        /// <summary>
        /// 切换组排模式
        /// </summary>
        private void ToggleSquadMode()
        {
            _squadMode = !_squadMode;
            OnSquadModeChanged();
        }

        /// <summary>
        /// 新增：切换Boss队友状态
        /// </summary>
        private void ToggleBossTeammates()
        {
            _allowBossTeammates = !_allowBossTeammates;
            OnBossTeammatesChanged();
        }

        /// <summary>
        /// 新增：切换仅匹配鸭鸭队友状态
        /// </summary>
        private void ToggleOnlyNormalTeammates()
        {
            _onlyNormalTeammates = !_onlyNormalTeammates;
            OnOnlyNormalTeammatesChanged();
        }

        /// <summary>
        /// 新增：切换鸭币检测状态
        /// </summary>
        private void ToggleMoneyCheck()
        {
            _enableMoneyCheck = !_enableMoneyCheck;
            OnEnableMoneyCheckChanged();
        }

        // 新增：切换贪吃的狗功能
        private void ToggleGreedyRat()
        {
            _enableGreedyRat = !_enableGreedyRat;
            OnGreedyRatChanged();
        }

        // 新增：切换狗功能
        private void ToggleDogFunction()
        {
            _enableDogFunction = !_enableDogFunction;
            OnDogFunctionChanged();
        }

        // 新增：切换队友状态HUD显示
        private void ToggleTeammateHUD()
        {
            _showTeammateHUD = !_showTeammateHUD;
            ShowNotification(_showTeammateHUD ? "队友状态HUD已开启" : "队友状态HUD已关闭");
        }

        // 新增：贪吃的狗状态改变处理
        private void OnGreedyRatChanged()
        {
            if (_enableGreedyRat)
            {
                Debug.Log("贪吃的狗功能已启用");
                ShowNotification("贪吃的狗功能: 已启用");

                // 如果已经在对局中，立即生成贪吃的狗
                if (_isInRaid && _teammateSpawnEnabled)
                {
                    StartCoroutine(SpawnGreedyRat());
                }
            }
            else
            {
                Debug.Log("贪吃的狗功能已禁用");
                ShowNotification("贪吃的狗功能: 已禁用");

                // 清理贪吃的狗
                if (_greedyRatTeammate != null)
                {
                    _teammates.Remove(_greedyRatTeammate);
                    if (!IsAIDead(_greedyRatTeammate))
                    {
                        UnityEngine.Object.Destroy(_greedyRatTeammate.gameObject);
                    }
                    _greedyRatTeammate = null;
                }
            }
        }

        // 新增：狗功能状态改变处理
        private void OnDogFunctionChanged()
        {
            if (_enableDogFunction)
            {
                Debug.Log("狗功能已启用");
                ShowNotification("狗功能: 已启用 - 第一个队友将显示为狗狗");
            }
            else
            {
                Debug.Log("狗功能已禁用");
                ShowNotification("狗功能: 已禁用 - 将排除玩家自带狗，第一个队友正常显示");

                // 如果已经在对局中，重新设置队友名称
                if (_isInRaid)
                {
                    foreach (var teammate in _teammates)
                    {
                        if (teammate != null && !IsAIDead(teammate))
                        {
                            // 重新设置队友显示名称
                            string newName = GetTeammateDisplayName(teammate);
                            Debug.Log($"重新设置队友名称: {newName}");
                        }
                    }
                }
            }
        }

        private void OnTeammateToggleChanged()
        {
            if (_teammateSpawnEnabled)
            {
                Debug.Log("队友生成已启用");
                ShowNotification("队友生成: 已启用");
                if (_isInRaid && !_hasSpawned && !_isSpawning)
                {
                    StartCoroutine(InitialSpawnRoutine());
                }
            }
            else
            {
                Debug.Log("队友生成已禁用");
                ShowNotification("队友生成: 已禁用");
                if (_isInRaid)
                {
                    ClearTeammates();
                }
            }
        }

        private void OnSquadModeChanged()
        {
            if (_squadMode)
            {
                Debug.Log("组排模式已启用");
                ShowNotification("组排模式: 已启用");
            }
            else
            {
                Debug.Log("组排模式已禁用");
                ShowNotification("组排模式: 已禁用");
            }
        }

        // 新增：Boss队友状态改变处理
        private void OnBossTeammatesChanged()
        {
            if (_allowBossTeammates)
            {
                Debug.Log("Boss队友匹配已启用");
                ShowNotification("Boss队友: 已启用");
            }
            else
            {
                Debug.Log("Boss队友匹配已禁用");
                ShowNotification("Boss队友: 已禁用");
            }
        }

        // 新增：仅匹配鸭鸭队友状态改变处理
        private void OnOnlyNormalTeammatesChanged()
        {
            if (_onlyNormalTeammates)
            {
                Debug.Log("仅匹配鸭鸭队友模式已启用");
                ShowNotification("仅匹配鸭鸭队友: 已启用");
            }
            else
            {
                Debug.Log("仅匹配鸭鸭队友模式已禁用");
                ShowNotification("仅匹配鸭鸭队友: 已禁用");
            }
        }

        // 新增：鸭币检测状态改变处理
        private void OnEnableMoneyCheckChanged()
        {
            if (_enableMoneyCheck)
            {
                Debug.Log("鸭币检测队友等级已启用");
                ShowNotification("p2w是对的！");
            }
            else
            {
                Debug.Log("鸭币检测队友等级已禁用");
                ShowNotification("你不愿意花钱换体验了吗，呜呜呜");
                // 禁用时重置检测状态
                ResetMoneyCheck();
            }
        }

        // 显示通知方法
        private void ShowNotification(string message)
        {
            try
            {
                if (LevelManager.Instance != null && LevelManager.Instance.MainCharacter != null)
                {
                    LevelManager.Instance.MainCharacter.PopText(message);
                }
                else
                {
                    Debug.Log($"[队友MOD] 通知: {message}");
                }
            }
            catch (Exception ex)
            {
                Debug.Log($"[队友MOD] 显示通知失败: {ex.Message}");
            }
        }
        #endregion

        #region 跟随控制修复 - 贪吃的狗独立跟随
        // 修改：处理队友跟随 - 贪吃的狗独立处理
        private void HandleTeammateFollow()
        {
            // 新增：检查跟随阻断计时器
            if (TeammateFollowBlockTimer >= 0f)
            {
                Debug.Log($"跟随阻断进行中，剩余时间: {TeammateFollowBlockTimer:F1}秒");
                return;
            }

            Vector3 playerPosition = GetPlayerPosition();
            if (playerPosition == Vector3.zero) return;

            foreach (AICharacterController ai in _teammates)
            {
                if (ai == null || IsAIDead(ai) || IsPetAI(ai)) continue;

                try
                {
                    // 贪吃的狗使用独立的跟随逻辑
                    if (ai == _greedyRatTeammate || (ai.GetComponent<RatMarkerComponent>() != null && ai.GetComponent<RatMarkerComponent>().isGreedyRat))
                    {
                        HandleRatFollow(ai, playerPosition);
                        continue;
                    }

                    if (_teammatesHalted)
                    {
                        ai.StopMove();
                        continue;
                    }

                    // 检查是否正在进行手动移动
                    bool isManualMoving = false;
                    float manualMoveEndTime = 0f;

                    if (_manualMoveInProgress.TryGetValue(ai, out isManualMoving) && isManualMoving)
                    {
                        if (_manualMoveEndTime.TryGetValue(ai, out manualMoveEndTime))
                        {
                            if (Time.time < manualMoveEndTime)
                            {
                                continue;
                            }
                            else
                            {
                                _manualMoveInProgress[ai] = false;
                                // 更新指令状态
                                _currentCommands[ai] = "跟随";
                            }
                        }
                    }

                    NavMeshAgent navAgent = ai.GetComponent<NavMeshAgent>();
                    if (navAgent != null && navAgent.hasPath && !navAgent.isStopped)
                    {
                        if (!isManualMoving)
                        {
                            continue;
                        }
                    }

                    Vector3 followPos = CalculateFollowPosition(ai);
                    float distance = Vector3.Distance(ai.transform.position, playerPosition);

                    if (distance > _positionAdjustThreshold)
                    {
                        ai.StopMove();
                        ai.MoveToPos(followPos);
                        Debug.Log($"调整队友位置，距离: {distance:F1}");
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("处理跟随时出错: " + ex.Message);
                }
            }
        }

        // 新增：贪吃的狗独立跟随逻辑
        private void HandleRatFollow(AICharacterController rat, Vector3 playerPosition)
        {
            if (rat == null || IsAIDead(rat)) return;

            try
            {
                // 贪吃的狗不响应立正命令
                if (_teammatesHalted)
                {
                    return; // 贪吃的狗继续自由活动
                }

                float distanceToPlayer = Vector3.Distance(rat.transform.position, playerPosition);

                // 贪吃的狗保持更远的跟随距离，更自由
                if (distanceToPlayer > _followDistance * 1.5f)
                {
                    Vector3 followPos = CalculateFollowPosition(rat);
                    rat.StopMove();
                    rat.MoveToPos(followPos);
                    Debug.Log($"调整贪吃的狗位置，距离: {distanceToPlayer:F1}");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("处理贪吃的狗跟随时出错: " + ex.Message);
            }
        }
        #endregion

        #region F2菜单系统 - 添加狗功能开关
        private void DrawF2Menu()
        {
            if (!_f2MenuOpen || !_guiStylesInitialized) return;

            _f2MenuRect = GUI.Window(999, _f2MenuRect, F2MenuWindow, " ", _modernWindowStyle);

            if (_showSquadSelection)
            {
                DrawSquadSelectionWindow();
            }
        }

        private void F2MenuWindow(int windowID)
        {
            GUILayout.BeginVertical();

            GUILayout.BeginHorizontal();
            GUILayout.Label("🤖 野排/组排功能", _titleStyle);
            GUILayout.FlexibleSpace();

            if (GUILayout.Button("×", _smallButtonStyle, GUILayout.Width(30), GUILayout.Height(25)))
            {
                _f2MenuOpen = false;
                _showSquadSelection = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(10);

            // 修复：使用正确的滚动视图实现
            _f2ScrollPosition = GUILayout.BeginScrollView(_f2ScrollPosition, false, true,
                GUILayout.Width(380), GUILayout.Height(650));

            GUILayout.BeginVertical(_contentStyle);

            GUILayout.BeginVertical(_cardStyle);
            GUILayout.Label("🔧 基本设置", _headerLabelStyle);
            GUILayout.Space(8);

            bool oldEnabled = _teammateSpawnEnabled;
            _teammateSpawnEnabled = GUILayout.Toggle(_teammateSpawnEnabled,
                _teammateSpawnEnabled ? "✅ 队友生成已启用" : "❌ 队友生成已禁用",
                _toggleStyle);

            if (oldEnabled != _teammateSpawnEnabled)
            {
                OnTeammateToggleChanged();
            }

            GUILayout.Space(8);

            GUILayout.Label($"队友数量: {_teammateCount}", _largeStatusStyle);
            float newTeammateCount = GUILayout.HorizontalSlider(_teammateCountSlider, 1f, 10f);
            if (Mathf.Abs(newTeammateCount - _teammateCountSlider) > 0.1f)
            {
                _teammateCountSlider = newTeammateCount;
                _teammateCount = Mathf.RoundToInt(_teammateCountSlider);
                Debug.Log($"设置队友数量为: {_teammateCount}");
            }

            GUILayout.Space(8);

            GUILayout.Label($"最大总生成数: {_maxTotalTeammates}", _largeStatusStyle);
            float newMaxTotal = GUILayout.HorizontalSlider(_maxTotalTeammatesSlider, 2f, 30f);
            if (Mathf.Abs(newMaxTotal - _maxTotalTeammatesSlider) > 0.1f)
            {
                _maxTotalTeammatesSlider = newMaxTotal;
                _maxTotalTeammates = Mathf.RoundToInt(_maxTotalTeammatesSlider);
                Debug.Log($"设置最大总生成数为: {_maxTotalTeammates}");
            }

            GUILayout.Space(8);

            // 新增：仅匹配鸭鸭队友开关 - 默认开启
            bool oldNormalOnly = _onlyNormalTeammates;
            _onlyNormalTeammates = GUILayout.Toggle(_onlyNormalTeammates,
                _onlyNormalTeammates ? "✅ 仅匹配\"鸭鸭\"队友" : "❌ 匹配所有类型队友",
                _toggleStyle);

            if (oldNormalOnly != _onlyNormalTeammates)
            {
                OnOnlyNormalTeammatesChanged();
            }

            GUILayout.Space(8);

            // 新增：Boss队友匹配开关 - 修改：默认开启
            bool oldBossEnabled = _allowBossTeammates;
            _allowBossTeammates = GUILayout.Toggle(_allowBossTeammates,
                _allowBossTeammates ? "✅ 允许匹配Boss队友" : "❌ 禁用Boss队友匹配",
                _toggleStyle);

            if (oldBossEnabled != _allowBossTeammates)
            {
                OnBossTeammatesChanged();
            }

            GUILayout.Space(8);

            // 新增：Boss刷新率滑块 - 修改：默认设置为10%
            GUILayout.Label($"Boss刷新率: {_bossSpawnChance * 100}%", _largeStatusStyle);
            float newBossChance = GUILayout.HorizontalSlider(_bossSpawnChance, 0f, 1f);
            if (Mathf.Abs(newBossChance - _bossSpawnChance) > 0.01f)
            {
                _bossSpawnChance = newBossChance;
                Debug.Log($"设置Boss刷新率为: {_bossSpawnChance * 100}%");
            }

            GUILayout.Space(8);

            // 新增：鸭币检测开关
            bool oldMoneyCheck = _enableMoneyCheck;
            _enableMoneyCheck = GUILayout.Toggle(_enableMoneyCheck,
                _enableMoneyCheck ? "✅ 鸭币检测队友等级" : "❌ 鸭币检测队友等级",
                _toggleStyle);

            if (oldMoneyCheck != _enableMoneyCheck)
            {
                OnEnableMoneyCheckChanged();
            }

            GUILayout.Space(8);

            // 新增：贪吃的狗开关
            bool oldGreedyRat = _enableGreedyRat;
            _enableGreedyRat = GUILayout.Toggle(_enableGreedyRat,
                _enableGreedyRat ? "✅ 贪吃的狗特殊队友" : "❌ 贪吃的狗特殊队友",
                _toggleStyle);

            if (oldGreedyRat != _enableGreedyRat)
            {
                OnGreedyRatChanged();
            }

            GUILayout.Space(8);

            // 新增：狗功能开关
            bool oldDogFunction = _enableDogFunction;
            _enableDogFunction = GUILayout.Toggle(_enableDogFunction,
                _enableDogFunction ? "✅ 狗功能 (第一个队友显示为狗狗)" : "❌ 狗功能 (排除玩家自带狗)",
                _toggleStyle);

            if (oldDogFunction != _enableDogFunction)
            {
                OnDogFunctionChanged();
            }

            GUILayout.Space(8);

            // 新增：队友状态HUD开关
            bool oldHUD = _showTeammateHUD;
            _showTeammateHUD = GUILayout.Toggle(_showTeammateHUD,
                _showTeammateHUD ? "✅ 队友状态HUD显示" : "❌ 队友状态HUD隐藏",
                _toggleStyle);

            if (oldHUD != _showTeammateHUD)
            {
                ShowNotification(_showTeammateHUD ? "队友状态HUD已开启" : "队友状态HUD已关闭");
            }

            if (_enableMoneyCheck)
            {
                GUILayout.Space(5);
                GUILayout.Label($"USEC队友: {_moneyCostForUSEC} 鸭币", _largeStatusStyle);
                GUILayout.Label($"Raider队友: {_moneyCostForRaider} 鸭币", _largeStatusStyle);
                GUILayout.Label($"Boss队友: {_moneyCostForBoss} 鸭币", _largeStatusStyle);
                GUILayout.Label($"绿玩队友: {_moneyCostForLittleBoss} 鸭币", _largeStatusStyle); // 新增
                GUILayout.Label($"当前等级: {_currentTeammateLevel}", _largeStatusStyle);
                GUILayout.Label($"已检测: {_hasMoneyChecked}", _largeStatusStyle);
                GUILayout.Label($"绿玩参数: {_littleBossSteps}", _largeStatusStyle); // 新增
            }

            GUILayout.EndVertical();

            GUILayout.Space(10);

            GUILayout.BeginVertical(_cardStyle);
            GUILayout.Label("🎯 组排模式设置", _headerLabelStyle);
            GUILayout.Space(8);

            bool oldSquadMode = _squadMode;
            _squadMode = GUILayout.Toggle(_squadMode, "启用组排模式", _toggleStyle);
            if (oldSquadMode != _squadMode)
            {
                OnSquadModeChanged();
            }

            if (_squadMode)
            {
                GUILayout.Space(5);

                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical(GUILayout.Width(180));
                GUILayout.Label("预设1:", _largeStatusStyle);
                string preset1Name = _squadPreset1 != null ? GetShortPresetName(_squadPreset1.name) : "未设置";
                GUILayout.Label(preset1Name, _largeStatusStyle);
                GUILayout.EndVertical();

                GUILayout.BeginVertical(GUILayout.Width(180));
                GUILayout.Label("预设2:", _largeStatusStyle);
                string preset2Name = _squadPreset2 != null ? GetShortPresetName(_squadPreset2.name) : "未设置";
                GUILayout.Label(preset2Name, _largeStatusStyle);
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();

                GUILayout.Space(8);

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("设置组排预设", _smallButtonStyle))
                {
                    _showSquadSelection = true;
                }

                if (GUILayout.Button("清除预设", _smallButtonStyle))
                {
                    _squadPreset1 = null;
                    _squadPreset2 = null;
                    Debug.Log("已清除组排预设");
                    ShowNotification("组排预设已清除");
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();

            GUILayout.Space(10);

            GUILayout.BeginVertical(_cardStyle);
            // 修改：更新控制按键说明，添加F4按键
            GUILayout.Label("🎮 控制按键说明", _headerLabelStyle);
            GUILayout.Space(5);
            GUILayout.Label("🖱️ 狗标中键: 全体前进", _largeStatusStyle);
            GUILayout.Label("🖱️ 侧键4/J键: 摸物资", _largeStatusStyle);
            GUILayout.Label("🔘 H键: 全体打药", _largeStatusStyle);
            GUILayout.Label("🖱️ 侧键3/K键: 上交物品", _largeStatusStyle);
            GUILayout.Label("🔘 R键: 全体换弹", _largeStatusStyle);
            GUILayout.Label("🛑 F3键: 立正/解除", _largeStatusStyle);
            GUILayout.Label("📊 F4键: 切换HUD显示", _largeStatusStyle); // 新增
            GUILayout.EndVertical();

            GUILayout.Space(10);

            GUILayout.BeginVertical(_cardStyle);
            GUILayout.Label("📊 状态信息", _headerLabelStyle);
            GUILayout.Space(5);
            GUILayout.Label($"当前存活: {_currentAliveCount}/{_teammateCount}", _largeStatusStyle);
            GUILayout.Label($"总生成数: {_totalSpawnedCount}/{_maxTotalTeammates}", _largeStatusStyle);
            GUILayout.Label($"可用预设: {(_validPresets != null ? _validPresets.Count : 0)} 种敌人", _largeStatusStyle);
            GUILayout.Label($"Boss刷新率: {_bossSpawnChance * 100}%", _largeStatusStyle);
            GUILayout.Label($"Boss队友: {(_allowBossTeammates ? "✅ 启用" : "❌ 禁用")}", _largeStatusStyle);
            GUILayout.Label($"仅鸭鸭队友: {(_onlyNormalTeammates ? "✅ 启用" : "❌ 禁用")}", _largeStatusStyle);
            GUILayout.Label($"鸭币检测: {(_enableMoneyCheck ? "✅ 启用" : "❌ 禁用")}", _largeStatusStyle);
            GUILayout.Label($"贪吃的狗: {(_enableGreedyRat ? "✅ 启用" : "❌ 禁用")}", _largeStatusStyle);
            GUILayout.Label($"狗功能: {(_enableDogFunction ? "✅ 启用" : "❌ 禁用")}", _largeStatusStyle);
            GUILayout.Label($"状态HUD: {(_showTeammateHUD ? "✅ 启用" : "❌ 禁用")}", _largeStatusStyle);
            GUILayout.Label($"当前等级: {_currentTeammateLevel}", _largeStatusStyle);
            GUILayout.Label($"绿玩参数: {_littleBossSteps}", _largeStatusStyle); // 新增
            GUILayout.EndVertical();

            GUILayout.Space(10);

            if (GUILayout.Button("立即生成队友", _tabButtonStyle, GUILayout.Height(35)))
            {
                if (_isInRaid && _teammateSpawnEnabled)
                {
                    StartCoroutine(SpawnSingleTeammate(_teammates.Count, false));
                    ShowNotification("正在生成队友...");
                }
                else
                {
                    ShowNotification("无法生成队友: 不在对局中或队友生成已禁用");
                }
            }

            GUILayout.EndVertical();
            GUILayout.EndScrollView();

            GUILayout.EndVertical();

            GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }

        private void DrawSquadSelectionWindow()
        {
            float windowWidth = 450f;
            float windowHeight = 500f;
            float windowX = _f2MenuRect.x;
            float windowY = _f2MenuRect.y + _f2MenuRect.height + 10f;

            if (windowY + windowHeight > Screen.height)
            {
                windowY = Screen.height - windowHeight - 20f;
            }

            Rect squadWindowRect = new Rect(windowX, windowY, windowWidth, windowHeight);
            GUI.ModalWindow(998, squadWindowRect, SquadSelectionWindow, "🎯 设置组排预设", _modernWindowStyle);
        }

        private void SquadSelectionWindow(int windowID)
        {
            GUILayout.BeginVertical();

            GUILayout.Label("请选择两个队友类型作为组排预设:", _headerLabelStyle);
            GUILayout.Space(10);

            _squadScrollPosition = GUILayout.BeginScrollView(_squadScrollPosition, GUILayout.Height(350));

            GUILayout.Label("普通敌人:", _headerLabelStyle);
            foreach (var preset in _normalPresets)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(GetShortPresetName(preset.name), GUILayout.Width(250));

                GUILayout.BeginVertical(GUILayout.Width(150));
                if (GUILayout.Button("设为预设1", _smallButtonStyle))
                {
                    _squadPreset1 = preset;
                    Debug.Log($"设置组排预设1: {preset.name}");
                }

                if (GUILayout.Button("设为预设2", _smallButtonStyle))
                {
                    _squadPreset2 = preset;
                    Debug.Log($"设置组排预设2: {preset.name}");
                }
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
                GUILayout.Space(5);
            }

            GUILayout.Space(10);

            GUILayout.Label("Boss敌人:", _headerLabelStyle);
            foreach (var preset in _bossPresets)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(GetShortPresetName(preset.name), GUILayout.Width(250));

                GUILayout.BeginVertical(GUILayout.Width(150));
                if (GUILayout.Button("设为预设1", _smallButtonStyle))
                {
                    _squadPreset1 = preset;
                    Debug.Log($"设置组排预设1: {preset.name}");
                }

                if (GUILayout.Button("设为预设2", _smallButtonStyle))
                {
                    _squadPreset2 = preset;
                    Debug.Log($"设置组排预设2: {preset.name}");
                }
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
                GUILayout.Space(5);
            }

            GUILayout.EndScrollView();

            GUILayout.Space(10);

            GUILayout.BeginVertical(_cardStyle);
            GUILayout.Label("当前组排预设:", _headerLabelStyle);
            string preset1Info = _squadPreset1 != null ? GetShortPresetName(_squadPreset1.name) : "未设置";
            string preset2Info = _squadPreset2 != null ? GetShortPresetName(_squadPreset2.name) : "未设置";
            GUILayout.Label($"预设1: {preset1Info}", _largeStatusStyle);
            GUILayout.Label($"预设2: {preset2Info}", _largeStatusStyle);
            GUILayout.EndVertical();

            GUILayout.Space(10);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("确认保存", _tabButtonStyle, GUILayout.Height(35)))
            {
                if (_squadPreset1 != null || _squadPreset2 != null)
                {
                    _showSquadSelection = false;
                    string message = "组排预设已保存: ";
                    if (_squadPreset1 != null) message += $"预设1={GetShortPresetName(_squadPreset1.name)}";
                    if (_squadPreset2 != null) message += $", 预设2={GetShortPresetName(_squadPreset2.name)}";
                    Debug.Log(message);
                    ShowNotification("组排预设已保存");
                }
                else
                {
                    ShowNotification("请至少设置一个预设");
                }
            }

            if (GUILayout.Button("取消", _smallButtonStyle, GUILayout.Height(35)))
            {
                _showSquadSelection = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
        }

        private void CheckF2Key()
        {
            if (Input.GetKeyDown(KeyCode.F2))
            {
                _f2MenuOpen = !_f2MenuOpen;
                _showSquadSelection = false;
                Debug.Log(_f2MenuOpen ? "打开F2队友控制菜单" : "关闭F2队友控制菜单");
            }
        }

        private void CheckF3Key()
        {
            if (Input.GetKeyDown(KeyCode.F3) && Time.time - _lastF3PressTime >= _f3Cooldown)
            {
                _lastF3PressTime = Time.time;
                ToggleTeammatesHalt();
            }
        }

        private void ToggleTeammatesHalt()
        {
            _teammatesHalted = !_teammatesHalted;

            if (_teammatesHalted)
            {
                foreach (AICharacterController ai in _teammates)
                {
                    if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                    {
                        ai.StopMove();
                        if (ai.GetComponent<NavMeshAgent>() != null)
                        {
                            ai.GetComponent<NavMeshAgent>().isStopped = true;
                        }
                        // 更新指令状态
                        _currentCommands[ai] = "立正";
                    }
                }
                string randomText = _haltTexts[UnityEngine.Random.Range(0, _haltTexts.Count)];
                ShowNotification(randomText);
                Debug.Log("队友已立正！");
            }
            else
            {
                foreach (AICharacterController ai in _teammates)
                {
                    if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                    {
                        if (ai.GetComponent<NavMeshAgent>() != null)
                        {
                            ai.GetComponent<NavMeshAgent>().isStopped = false;
                        }
                        // 更新指令状态
                        _currentCommands[ai] = "跟随";
                    }
                }
                string randomText = _resumeTexts[UnityEngine.Random.Range(0, _resumeTexts.Count)];
                ShowNotification(randomText);
                Debug.Log("队友已解除立正！");
                HandleTeammateFollow();
            }
        }
        #endregion

        #region 工具方法
        private void CleanupDeadTeammates()
        {
            for (int i = _teammates.Count - 1; i >= 0; i--)
            {
                if (_teammates[i] == null || IsAIDead(_teammates[i]))
                {
                    AICharacterController deadAI = _teammates[i];
                    if (deadAI != null)
                    {
                        if (_assignedPositions.ContainsKey(deadAI))
                        {
                            _assignedPositions.Remove(deadAI);
                        }

                        if (_bossTeammates.ContainsKey(deadAI))
                        {
                            _bossTeammates.Remove(deadAI);
                        }

                        if (_respawnCounts.ContainsKey(deadAI))
                        {
                            int respawnCount = _respawnCounts[deadAI];
                            if (respawnCount >= _maxRespawnCount)
                            {
                                Debug.Log($"队友已达到最大复活次数 {respawnCount}/{_maxRespawnCount}，不再复活");
                            }
                            _respawnCounts.Remove(deadAI);
                        }

                        // 清理手动移动状态
                        if (_manualMoveInProgress.ContainsKey(deadAI))
                        {
                            _manualMoveInProgress.Remove(deadAI);
                        }
                        if (_manualMoveEndTime.ContainsKey(deadAI))
                        {
                            _manualMoveEndTime.Remove(deadAI);
                        }

                        // 清理队友编号和名称（但不回收名称，因为名称池已经固定）
                        if (_teammateNumbers.ContainsKey(deadAI))
                        {
                            _teammateNumbers.Remove(deadAI);
                        }

                        // 清理当前指令
                        if (_currentCommands.ContainsKey(deadAI))
                        {
                            _currentCommands.Remove(deadAI);
                        }

                        // 清理贪吃的狗引用
                        if (deadAI == _greedyRatTeammate)
                        {
                            _greedyRatTeammate = null;
                        }
                    }
                    _teammates.RemoveAt(i);
                }
            }
        }

        private int CountAliveTeammates()
        {
            int count = 0;
            foreach (AICharacterController ai in _teammates)
            {
                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    count++;
                }
            }
            return count;
        }

        private bool IsAIDead(AICharacterController ai)
        {
            if (ai == null) return true;
            try
            {
                return (ai.gameObject == null || !ai.gameObject.activeInHierarchy || ai.CharacterMainControl == null);
            }
            catch { return true; }
        }

        private Vector3 GetPlayerPosition()
        {
            try
            {
                CharacterMainControl player = _cachedPlayerControl ?? GetPlayerCharacterMainControl();
                return (player != null) ? player.transform.position : Vector3.zero;
            }
            catch { return Vector3.zero; }
        }

        private CharacterMainControl GetPlayerCharacterMainControl()
        {
            try
            {
                _cachedPlayerControl = CharacterMainControl.Main ?? ((LevelManager.Instance != null) ? LevelManager.Instance.MainCharacter : null);
                return _cachedPlayerControl;
            }
            catch { return null; }
        }

        private bool IsInBase()
        {
            try
            {
                string name = SceneManager.GetActiveScene().name;
                return (name.Contains("Base") || name.Contains("Hideout") || name.Contains("MainMenu") || name.Contains("Lobby"));
            }
            catch { return false; }
        }

        private bool IsInValidLevel()
        {
            try
            {
                if (IsInBase()) return false;
                string name = SceneManager.GetActiveScene().name;
                return (name.Contains("Level_") || name.Contains("Map_") || name.Contains("Factory") ||
                       name.Contains("Customs") || name.Contains("Woods") || name.Contains("Shoreline") ||
                       name.Contains("Interchange") || name.Contains("Labs"));
            }
            catch { return false; }
        }

        // 修改：清理队友时处理贪吃的狗
        private void ClearTeammates()
        {
            foreach (AICharacterController ai in _teammates)
            {
                if (ai != null)
                {
                    try { UnityEngine.Object.Destroy(ai.gameObject); }
                    catch { }
                }
            }
            _teammates.Clear();
            _spawnedAIs.Clear();
            _respawnCounts.Clear();
            _assignedPositions.Clear();
            _bossTeammates.Clear();
            _manualMoveInProgress.Clear();
            _manualMoveEndTime.Clear();
            _teammateNumbers.Clear();
            _currentCommands.Clear();
            _currentAliveCount = 0;
            _hasSpawned = false;
            _isSpawning = false;
            _isRespawning = false;
            _teammatesHalted = false;

            // 新增：清理贪吃的狗引用
            _greedyRatTeammate = null;

            // 清空AI拾取的物品记录
            _aiPickedItems.Clear();

            // 重置跟随阻断计时器
            TeammateFollowBlockTimer = 0f;

            // 重置队友计数器
            _teammateCounter = 0;
        }

        public void Cleanup()
        {
            Debug.Log("清理怪物生成系统");
            _isInRaid = false;
            _cachedPlayerControl = null;
            ClearTeammates();

            _prefabsInitialized = false;
            _eggPrefab = null;
            if (_validPresets != null)
            {
                _validPresets.Clear();
            }
            if (_bossPresets != null)
            {
                _bossPresets.Clear();
            }
            if (_normalPresets != null)
            {
                _normalPresets.Clear();
            }
        }

        private string GetShortPresetName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return "未知";

            string name = fullName.Replace("(Clone)", "");

            if (name.Length > 15)
            {
                if (name.Contains("_"))
                {
                    string[] parts = name.Split('_');
                    if (parts.Length > 1)
                    {
                        return parts[parts.Length - 1];
                    }
                }
                return name.Substring(0, 15) + "...";
            }

            return name;
        }

        // 新增：强制停止所有手动移动，恢复鸭鸭跟随
        private void ForceStopAllManualMoves()
        {
            foreach (AICharacterController ai in _teammates)
            {
                if (ai != null && !IsAIDead(ai) && !IsPetAI(ai))
                {
                    _manualMoveInProgress[ai] = false;

                    // 重新启用NavMeshAgent的自动行为
                    NavMeshAgent navAgent = ai.GetComponent<NavMeshAgent>();
                    if (navAgent != null)
                    {
                        navAgent.autoRepath = true;
                    }
                }
            }
            Debug.Log("已强制停止所有手动移动，恢复鸭鸭跟随模式");
        }
        #endregion

        #region GUI渲染
        private void OnGUI()
        {
            if (!_guiStylesInitialized)
            {
                InitializeGUIStyles();
            }

            DrawTeammateMenu();
            DrawF2Menu();
            DrawTeammateHUD(); // 新增：绘制队友状态HUD
        }
        #endregion

        #region 公共方法
        public void StopSpawning()
        {
            Debug.Log("停止队友生成");
            _isInRaid = false;
        }

        public void StartSpawningManual()
        {
            if (_isInRaid) return;
            Debug.Log("手动启动队友生成");
            _isInRaid = true;
            OnEnterRaid();
        }

        public int GetCurrentTeammateCount()
        {
            return CountAliveTeammates();
        }

        public int GetMaxTeammateCount()
        {
            return _teammateCount;
        }

        public void SetTeammateCount(int count)
        {
            _teammateCount = Mathf.Clamp(count, 1, 10);
            _teammateCountSlider = _teammateCount;
            Debug.Log($"设置队友数量为: {_teammateCount}");
        }

        public void SetSpawnParameters(float spawnRadius, float minDistance, int maxAttempts)
        {
            _spawnRadius = Mathf.Max(2f, spawnRadius);
            _minSpawnDistance = Mathf.Max(1f, minDistance);
            _maxSpawnAttempts = Mathf.Max(5, maxAttempts);
            Debug.Log($"设置生成参数: 半径{_spawnRadius}, 最小距离{_minSpawnDistance}, 最大尝试{_maxSpawnAttempts}");
        }

        public string GetRespawnInfo()
        {
            int totalRespawns = 0;
            foreach (var count in _respawnCounts.Values)
            {
                totalRespawns += count;
            }
            return $"队友状态: 存活{_currentAliveCount}/{_teammateCount}, 总生成{_totalSpawnedCount}/{_maxTotalTeammates}, 总复活次数{totalRespawns}";
        }

        public void SetRespawnLimit(int maxRespawnCount, int maxTotalTeammates)
        {
            _maxRespawnCount = Mathf.Max(0, maxRespawnCount);
            _maxTotalTeammates = Mathf.Max(_teammateCount, maxTotalTeammates);
            _maxTotalTeammatesSlider = _maxTotalTeammates;
            Debug.Log($"设置复活限制: 单个队友最多复活{_maxRespawnCount}次, 总生成不超过{_maxTotalTeammates}个");
        }

        public void ForceReinitializePrefabs()
        {
            Debug.Log("强制重新初始化预制体");
            _prefabsInitialized = false;
            _eggPrefab = null;
            if (_validPresets != null)
            {
                _validPresets.Clear();
            }
            if (_bossPresets != null)
            {
                _bossPresets.Clear();
            }
            if (_normalPresets != null)
            {
                _normalPresets.Clear();
            }
            StartCoroutine(InitializePrefabsCoroutine());
        }

        public bool IsTeammateSpawningEnabled()
        {
            return _teammateSpawnEnabled;
        }

        public void SetTeammateSpawningEnabled(bool enabled)
        {
            _teammateSpawnEnabled = enabled;
            OnTeammateToggleChanged();
        }

        public int GetAvailablePresetCount()
        {
            return _validPresets != null ? _validPresets.Count : 0;
        }

        public void ToggleF2Menu()
        {
            _f2MenuOpen = !_f2MenuOpen;
        }

        public void SetSquadMode(bool enabled)
        {
            _squadMode = enabled;
            OnSquadModeChanged();
        }

        public void SetBossSpawnChance(float chance)
        {
            _bossSpawnChance = Mathf.Clamp01(chance);
            Debug.Log($"设置Boss刷新率为: {_bossSpawnChance * 100}%");
        }

        public void SetMinTeammateDistance(float distance)
        {
            _minTeammateDistance = Mathf.Max(1f, distance);
            Debug.Log($"设置队友间最小距离为: {_minTeammateDistance}");
        }

        public void ToggleTeammatesHaltState()
        {
            ToggleTeammatesHalt();
        }

        // 新增：设置Boss队友匹配状态
        public void SetBossTeammatesEnabled(bool enabled)
        {
            _allowBossTeammates = enabled;
            OnBossTeammatesChanged();
        }

        // 新增：设置仅匹配鸭鸭队友状态
        public void SetOnlyNormalTeammatesEnabled(bool enabled)
        {
            _onlyNormalTeammates = enabled;
            OnOnlyNormalTeammatesChanged();
        }

        // 新增：设置鸭币检测状态
        public void SetMoneyCheckEnabled(bool enabled)
        {
            _enableMoneyCheck = enabled;
            OnEnableMoneyCheckChanged();
        }

        // 新增：获取当前鸭币等级
        public string GetCurrentMoneyLevel()
        {
            return _currentTeammateLevel.ToString();
        }

        // 新增：获取鸭币检测状态
        public bool IsMoneyCheckEnabled()
        {
            return _enableMoneyCheck;
        }

        // 新增：手动重置鸭币检测
        public void ResetMoneyDetection()
        {
            ResetMoneyCheck();
            Debug.Log("鸭币检测状态已重置");
        }

        // 新增：设置贪吃的狗状态
        public void SetGreedyRatEnabled(bool enabled)
        {
            _enableGreedyRat = enabled;
            OnGreedyRatChanged();
        }

        // 新增：获取贪吃的狗状态
        public bool IsGreedyRatEnabled()
        {
            return _enableGreedyRat;
        }

        // 新增：设置狗功能状态
        public void SetDogFunctionEnabled(bool enabled)
        {
            _enableDogFunction = enabled;
            OnDogFunctionChanged();
        }

        // 新增：获取狗功能状态
        public bool IsDogFunctionEnabled()
        {
            return _enableDogFunction;
        }

        // 新增：设置队友状态HUD显示状态
        public void SetTeammateHUDEnabled(bool enabled)
        {
            _showTeammateHUD = enabled;
            ShowNotification(enabled ? "队友状态HUD已开启" : "队友状态HUD已关闭");
        }

        // 新增：获取队友状态HUD显示状态
        public bool IsTeammateHUDEnabled()
        {
            return _showTeammateHUD;
        }
        #endregion
    }
}
